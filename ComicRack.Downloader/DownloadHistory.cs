using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

		private readonly string file;

		private readonly Dictionary<string, DownloadedItem> items = new Dictionary<string, DownloadedItem>(StringComparer.OrdinalIgnoreCase);

		private Dictionary<string, string> libraryIndex;

		private DateTime libraryIndexTime;

		public DownloadHistory(string file)
		{
			this.file = file;
			try
			{
				if (File.Exists(file))
				{
					foreach (DownloadedItem item in JsonConvert.DeserializeObject<List<DownloadedItem>>(File.ReadAllText(file)) ?? new List<DownloadedItem>())
					{
						string key = Normalize(item.Url);
						if (key != null && !string.IsNullOrEmpty(item.Path))
						{
							items[key] = item;
						}
					}
				}
			}
			catch (Exception)
			{
				// A damaged history only means duplicates aren't found by it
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
			string key = Normalize(url);
			if (key == null || string.IsNullOrEmpty(path))
			{
				return;
			}
			lock (sync)
			{
				items[key] = new DownloadedItem { Url = url, Path = path, Title = title, Date = DateTime.Now };
				Save();
			}
		}

		private void Save()
		{
			try
			{
				// Entries whose file was deleted are dropped, so the history doesn't grow forever
				List<DownloadedItem> list = items.Values.Where(i => Exists(i.Path)).ToList();
				Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
				string temp = file + ".tmp";
				File.WriteAllText(temp, JsonConvert.SerializeObject(list, Formatting.Indented));
				if (File.Exists(file))
				{
					File.Delete(file);
				}
				File.Move(temp, file);
			}
			catch (Exception)
			{
			}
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
				.Where(p => !IsTrackingParameter(p.Split('=')[0]))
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
