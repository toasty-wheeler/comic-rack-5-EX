using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Data.SQLite;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader
{
	public class DownloadedItem
	{
		public string Url { get; set; }

		public string Path { get; set; }

		public string Title { get; set; }

		public DateTime Date { get; set; }

		[JsonIgnore]
		public bool InLibrary { get; set; }

		public string Describe()
		{
			string name = string.IsNullOrWhiteSpace(Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Title;
			return InLibrary
				? $"\"{name}\" is already in your library:\n{Path}"
				: $"\"{name}\" was already downloaded on {Date:d}:\n{Path}";
		}
	}

	// Remembers which pages were downloaded to which file, so the same gallery or chapter isn't
	// downloaded twice. A download only counts while its file is still there; books in the library
	// count too, because downloads store their source page in ComicInfo's Web field.
	public class DownloadHistory
	{
		private readonly object sync = new object();

		private readonly DownloaderStore store;

		private readonly Dictionary<string, DownloadedItem> items = new Dictionary<string, DownloadedItem>(StringComparer.OrdinalIgnoreCase);

		private Dictionary<string, string> libraryIndex;

		private DateTime libraryIndexTime;

		// Kept in the store's database.db (HDoujin Downloader's history table); a DownloadHistory.json
		// from an earlier version is moved into it
		public DownloadHistory(DownloaderStore store, string oldJsonFile = null)
		{
			this.store = store;
			try
			{
				store.Database(c =>
				{
					using (SQLiteCommand cmd = new SQLiteCommand("SELECT h.url, CAST(h.downloaded_on AS INTEGER), h.path, m.title FROM history h LEFT JOIN manga m ON m.url = h.url", c))
					using (SQLiteDataReader r = cmd.ExecuteReader())
					{
						while (r.Read())
						{
							string url = r.IsDBNull(0) ? null : Convert.ToString(r.GetValue(0));
							string key = Normalize(url);
							if (key == null)
							{
								continue;
							}
							long.TryParse(r.IsDBNull(1) ? null : Convert.ToString(r.GetValue(1), System.Globalization.CultureInfo.InvariantCulture), out long unix);
							items[key] = new DownloadedItem
							{
								Url = url,
								Path = r.IsDBNull(2) ? null : Convert.ToString(r.GetValue(2)),
								Title = r.IsDBNull(3) ? null : Convert.ToString(r.GetValue(3)),
								Date = unix > 0 ? DownloaderStore.FromUnixTime(unix) : DateTime.Now
							};
						}
					}
				});
			}
			catch (Exception)
			{
				// A damaged history only means duplicates aren't found by it
			}
			if (oldJsonFile != null && File.Exists(oldJsonFile))
			{
				try
				{
					List<DownloadedItem> old = JsonConvert.DeserializeObject<List<DownloadedItem>>(File.ReadAllText(oldJsonFile)) ?? new List<DownloadedItem>();
					AddMany(old.Where(i => i != null && Find(i.Url) == null));
					File.Move(oldJsonFile, oldJsonFile + ".imported");
				}
				catch (Exception)
				{
				}
			}
		}

		public int Count
		{
			get
			{
				lock (sync)
				{
					return items.Count;
				}
			}
		}

		// (web address, file) of every book in the library; read on the caller's thread
		public Func<IEnumerable<KeyValuePair<string, string>>> LibraryBooks { get; set; }

		public DownloadedItem Find(string url)
		{
			string key = Normalize(url);
			if (key == null)
			{
				return null;
			}
			DownloadedItem item;
			lock (sync)
			{
				items.TryGetValue(key, out item);
			}
			if (item != null && Exists(item.Path))
			{
				return item;
			}
			string path = FindInLibrary(key);
			return path == null ? null : new DownloadedItem { Url = url, Path = path, InLibrary = true, Title = System.IO.Path.GetFileNameWithoutExtension(path) };
		}

		public void Add(string url, string path, string title)
		{
			AddMany(new[] { new DownloadedItem { Url = url, Path = path, Title = title, Date = DateTime.Now } });
		}

		// Several at once (an import); entries without a URL or file are skipped. Returns how many were added.
		public int AddMany(IEnumerable<DownloadedItem> entries)
		{
			List<DownloadedItem> list = entries.Where(i => Normalize(i.Url) != null && !string.IsNullOrEmpty(i.Path)).ToList();
			if (list.Count == 0)
			{
				return 0;
			}
			lock (sync)
			{
				foreach (DownloadedItem i in list)
				{
					items[Normalize(i.Url)] = i;
				}
			}
			try
			{
				store.Database(c =>
				{
					using (SQLiteTransaction t = c.BeginTransaction())
					using (SQLiteCommand manga = new SQLiteCommand("INSERT OR IGNORE INTO manga (url, title, website) VALUES (@u, @t, @w); UPDATE manga SET title = COALESCE(@t, title) WHERE url = @u", c, t))
					using (SQLiteCommand history = new SQLiteCommand("INSERT OR REPLACE INTO history (url, downloaded_on, path) VALUES (@u, @d, @p)", c, t))
					{
						foreach (DownloadedItem i in list)
						{
							manga.Parameters.Clear();
							manga.Parameters.AddWithValue("@u", i.Url);
							manga.Parameters.AddWithValue("@t", (object)i.Title ?? DBNull.Value);
							manga.Parameters.AddWithValue("@w", (object)UrlUtility.Host(i.Url) ?? DBNull.Value);
							manga.ExecuteNonQuery();
							history.Parameters.Clear();
							history.Parameters.AddWithValue("@u", i.Url);
							history.Parameters.AddWithValue("@d", DownloaderStore.UnixTime(i.Date == default ? DateTime.Now : i.Date));
							history.Parameters.AddWithValue("@p", i.Path);
							history.ExecuteNonQuery();
						}
						t.Commit();
					}
				});
			}
			catch (Exception)
			{
				// Still known for this run
			}
			return list.Count;
		}

		private string FindInLibrary(string key)
		{
			Func<IEnumerable<KeyValuePair<string, string>>> books = LibraryBooks;
			if (books == null)
			{
				return null;
			}
			Dictionary<string, string> index;
			lock (sync)
			{
				if (libraryIndex == null || DateTime.Now - libraryIndexTime > TimeSpan.FromSeconds(15))
				{
					index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					try
					{
						foreach (KeyValuePair<string, string> book in books())
						{
							if (string.IsNullOrWhiteSpace(book.Key) || string.IsNullOrEmpty(book.Value))
							{
								continue;
							}
							// The Web field may hold several addresses
							foreach (string web in book.Key.Split(new[] { ' ', '\t', '\r', '\n', ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
							{
								string n = Normalize(web);
								if (n != null && !index.ContainsKey(n))
								{
									index[n] = book.Value;
								}
							}
						}
					}
					catch (Exception)
					{
						// The library changed while it was read; try again next time
					}
					libraryIndex = index;
					libraryIndexTime = DateTime.Now;
				}
				index = libraryIndex;
			}
			return index.TryGetValue(key, out string path) && Exists(path) ? path : null;
		}

		private static bool Exists(string path)
		{
			return !string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path));
		}

		// The same page often has several addresses: http/https, www., a trailing slash,
		// #fragments and tracking parameters are ignored
		public static string Normalize(string url)
		{
			if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
			{
				return null;
			}
			string host = uri.Host.ToLowerInvariant();
			if (host.StartsWith("www."))
			{
				host = host.Substring(4);
			}
			string path = uri.AbsolutePath.TrimEnd('/');
			IEnumerable<string> query = uri.Query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)
				// HDoujin Downloader saves some e-hentai links with an empty "?/" query
				.Where(p => p != "/" && !IsTrackingParameter(p.Split('=')[0]))
				.OrderBy(p => p, StringComparer.Ordinal);
			string q = string.Join("&", query);
			return host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port) + path + (q.Length > 0 ? "?" + q : string.Empty);
		}

		private static bool IsTrackingParameter(string name)
		{
			name = name.ToLowerInvariant();
			return name.StartsWith("utm_") || name == "fbclid" || name == "gclid" || name == "ref" || name == "source";
		}
	}

	public class DuplicateDownloadException : Exception
	{
		public DuplicateDownloadException(string message)
			: base(message)
		{
		}
	}
}
