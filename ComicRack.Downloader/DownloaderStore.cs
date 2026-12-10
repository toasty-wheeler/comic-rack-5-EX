using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader
{
	// The downloader's files, kept the way HDoujin Downloader keeps them:
	//   queue.manga   the download list ("[HDoujin Download List, V2.1]", one tab-separated line per download)
	//   database.db   SQLite: history (url, downloaded_on, path) and manga (what was downloaded),
	//                 plus comicrack_jobs (each download's log, options and files)
	//   backup.manga  the list as it was at the last start
	//   backups\[unix time] startup.zip   the files at each start (MaximumBackups are kept)
	// HDoujin Downloader's own folder can be imported (see Import).
	public class DownloaderStore
	{
		public const string ListHeader = "[HDoujin Download List, V2.1]";

		private const int Columns = 43;

		// Column numbers in queue.manga
		private const int ColTitle = 0, ColOriginalTitle = 1, ColChapters = 2, ColPages = 3, ColCircle = 6, ColArtist = 7, ColTags = 8,
			ColType = 12, ColCharacters = 15, ColLanguage = 16, ColSeries = 17, ColParody = 19, ColUrl = 20, ColFavicon = 21,
			ColWebsite = 22, ColSiteName = 23, ColFolder = 25, ColChapterProgress = 28, ColPageProgress = 29, ColStatus = 30,
			ColModule = 31, ColPath = 32, ColAdded = 33, ColFlag1 = 34, ColFlag2 = 35, ColAdult = 36, ColSize = 39;

		private static readonly string[] bookExtensions = { ".cbz", ".zip", ".cbr", ".rar", ".cb7", ".7z", ".cbt", ".cbw", ".pdf", ".epub" };

		private readonly object dbLock = new object();

		private SQLiteConnection db;

		public DownloaderStore(string folder)
		{
			Folder = folder;
		}

		public string Folder { get; }

		public string ListFile => Path.Combine(Folder, "queue.manga");

		public string BackupListFile => Path.Combine(Folder, "backup.manga");

		public string DatabaseFile => Path.Combine(Folder, "database.db");

		public string BackupFolder => Path.Combine(Folder, "backups");

		public int MaximumBackups { get; set; } = 3;

		#region Database

		// Runs with the open database; calls are serialized
		public T Database<T>(Func<SQLiteConnection, T> action)
		{
			lock (dbLock)
			{
				if (db == null)
				{
					Directory.CreateDirectory(Folder);
					SQLiteConnection c = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = DatabaseFile, Version = 3, JournalMode = SQLiteJournalModeEnum.Wal }.ToString());
					c.Open();
					CreateTables(c);
					db = c;
				}
				return action(db);
			}
		}

		public void Database(Action<SQLiteConnection> action)
		{
			Database<object>(c =>
			{
				action(c);
				return null;
			});
		}

		private static void CreateTables(SQLiteConnection c)
		{
			Execute(c, @"CREATE TABLE IF NOT EXISTS meta (revision int);
CREATE TABLE IF NOT EXISTS manga (title varchar(20), alternate_title varchar(20), original_title varchar(20), volumes int, chapters int, pages int, description varchar(20), status int, direction int, type int, tags varchar(20), day int, month int, year int, adult boolean, color boolean, author varchar(10), artist varchar(10), circle varchar(10), scanlator varchar(10), translator varchar(10), characters varchar(10), language int, series varchar(10), publisher varchar(10), parody varchar(10), convention varchar(10), copyright varchar(10), editor varchar(10), letterer varchar(10), url varchar(10) primary key, download_url varchar(10), cover_url varchar(10), favicon_url varchar(10), favicon_key varchar(10), website varchar(10));
CREATE TABLE IF NOT EXISTS history (url VARCHAR(10) PRIMARY KEY, downloaded_on DATE, path VARCHAR(25), FOREIGN KEY(url) REFERENCES manga(url) ON DELETE CASCADE);
CREATE TABLE IF NOT EXISTS comicrack_jobs (key TEXT PRIMARY KEY, id TEXT, data TEXT);");
			using (SQLiteCommand cmd = new SQLiteCommand("SELECT COUNT(*) FROM meta", c))
			{
				if (Convert.ToInt32(cmd.ExecuteScalar()) == 0)
				{
					Execute(c, "INSERT INTO meta (revision) VALUES (1)");
				}
			}
		}

		private static void Execute(SQLiteConnection c, string sql)
		{
			using (SQLiteCommand cmd = new SQLiteCommand(sql, c))
			{
				cmd.ExecuteNonQuery();
			}
		}

		public static long UnixTime(DateTime time)
		{
			return new DateTimeOffset(time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Local) : time).ToUnixTimeSeconds();
		}

		public static DateTime FromUnixTime(long seconds)
		{
			return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
		}

		#endregion

		#region Backups

		// Called once at startup, before anything is saved: backup.manga and a startup.zip
		public void StartupBackup()
		{
			try
			{
				if (!File.Exists(ListFile))
				{
					return;
				}
				if (File.Exists(ListFile))
				{
					File.Copy(ListFile, BackupListFile, overwrite: true);
				}
				Directory.CreateDirectory(BackupFolder);
				string zip = Path.Combine(BackupFolder, $"[{UnixTime(DateTime.Now)}] startup.zip");
				using (ZipOutputStream z = new ZipOutputStream(File.Create(zip)))
				{
					z.SetComment("Backup generated on " + DateTime.Now.ToString("G", CultureInfo.CurrentCulture));
					foreach (string file in new[] { BackupListFile, ListFile, DatabaseFile })
					{
						if (!File.Exists(file))
						{
							continue;
						}
						z.PutNextEntry(new ZipEntry(Path.GetFileName(file)) { DateTime = File.GetLastWriteTime(file) });
						// Shared read: the database may be open
						using (FileStream s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
						{
							s.CopyTo(z);
						}
						z.CloseEntry();
					}
				}
				foreach (FileInfo old in new DirectoryInfo(BackupFolder).GetFiles("[*] startup.zip").OrderByDescending(f => f.Name).Skip(Math.Max(1, MaximumBackups)))
				{
					old.Delete();
				}
			}
			catch (Exception)
			{
				// A backup that can't be made doesn't stop the downloader
			}
		}

		#endregion

		#region Download list

		public List<DownloadJob.Saved> LoadList()
		{
			List<DownloadJob.Saved> list = ReadList(ListFile);
			Dictionary<string, DownloadJob.Saved> extras = new Dictionary<string, DownloadJob.Saved>();
			try
			{
				Database(c =>
				{
					using (SQLiteCommand cmd = new SQLiteCommand("SELECT key, data FROM comicrack_jobs", c))
					using (SQLiteDataReader r = cmd.ExecuteReader())
					{
						while (r.Read())
						{
							try
							{
								extras[r.GetString(0)] = JsonConvert.DeserializeObject<DownloadJob.Saved>(r.GetString(1));
							}
							catch (Exception)
							{
							}
						}
					}
				});
			}
			catch (Exception)
			{
			}
			for (int i = 0; i < list.Count; i++)
			{
				if (extras.TryGetValue(Key(list[i]), out DownloadJob.Saved full) && full != null)
				{
					// What ComicRack knows beyond the list's columns (log, options, all files)
					full.Status = list[i].Status;
					full.Title = list[i].Title;
					list[i] = full;
				}
			}
			return list;
		}

		public void SaveList(IEnumerable<DownloadJob.Saved> jobs)
		{
			List<DownloadJob.Saved> list = jobs.ToList();
			Directory.CreateDirectory(Folder);
			StringBuilder text = new StringBuilder();
			text.Append(ListHeader).Append("\r\n");
			foreach (DownloadJob.Saved job in list)
			{
				text.Append(string.Join("\t", ToColumns(job).Select(Clean))).Append("\r\n");
			}
			string temp = ListFile + ".tmp";
			File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
			if (File.Exists(ListFile))
			{
				File.Replace(temp, ListFile, null);
			}
			else
			{
				File.Move(temp, ListFile);
			}
			Database(c =>
			{
				using (SQLiteTransaction t = c.BeginTransaction())
				{
					Execute(c, "DELETE FROM comicrack_jobs");
					using (SQLiteCommand cmd = new SQLiteCommand("INSERT OR REPLACE INTO comicrack_jobs (key, id, data) VALUES (@k, @i, @d)", c, t))
					{
						SQLiteParameter k = cmd.Parameters.Add("@k", System.Data.DbType.String);
						SQLiteParameter i = cmd.Parameters.Add("@i", System.Data.DbType.String);
						SQLiteParameter d = cmd.Parameters.Add("@d", System.Data.DbType.String);
						foreach (DownloadJob.Saved job in list)
						{
							k.Value = Key(job);
							i.Value = job.Id.ToString("N");
							d.Value = JsonConvert.SerializeObject(job);
							cmd.ExecuteNonQuery();
						}
					}
					t.Commit();
				}
			});
		}

		// A download's line is matched with its row in comicrack_jobs by its page and when it was added
		private static string Key(DownloadJob.Saved job)
		{
			return UnixTime(job.Added) + " " + job.Url;
		}

		private static string Clean(string value)
		{
			return (value ?? string.Empty).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
		}

		public static List<DownloadJob.Saved> ReadList(string file)
		{
			List<DownloadJob.Saved> list = new List<DownloadJob.Saved>();
			if (!File.Exists(file))
			{
				return list;
			}
			string[] lines = File.ReadAllLines(file, Encoding.UTF8);
			if (lines.Length == 0 || !lines[0].Trim().TrimStart('﻿').StartsWith("[HDoujin Download List", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidDataException(Path.GetFileName(file) + " isn't an HDoujin Downloader download list");
			}
			foreach (string line in lines.Skip(1))
			{
				if (string.IsNullOrWhiteSpace(line))
				{
					continue;
				}
				string[] c = line.Split('\t');
				if (c.Length < Columns)
				{
					Array.Resize(ref c, Columns);
				}
				DownloadJob.Saved job = FromColumns(c);
				if (job != null)
				{
					list.Add(job);
				}
			}
			return list;
		}

		private static DownloadJob.Saved FromColumns(string[] c)
		{
			string url = c[ColUrl]?.Trim();
			if (string.IsNullOrEmpty(url))
			{
				return null;
			}
			string statusText = c[ColStatus] ?? string.Empty;
			DownloadStatus status;
			string error = null;
			if (statusText.StartsWith("Completed", StringComparison.OrdinalIgnoreCase) || statusText.StartsWith("Skipped", StringComparison.OrdinalIgnoreCase))
			{
				status = DownloadStatus.Completed;
			}
			else if (statusText.StartsWith("Error", StringComparison.OrdinalIgnoreCase) || statusText.StartsWith("Failed", StringComparison.OrdinalIgnoreCase))
			{
				status = DownloadStatus.Failed;
				int open = statusText.IndexOf('(');
				error = open >= 0 ? statusText.Substring(open + 1).TrimEnd(')').Trim() : statusText;
			}
			else if (statusText.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase) || statusText.StartsWith("Canceled", StringComparison.OrdinalIgnoreCase) || statusText.StartsWith("Paused", StringComparison.OrdinalIgnoreCase))
			{
				status = DownloadStatus.Canceled;
			}
			else
			{
				// Queued, Downloading…: carries on
				status = DownloadStatus.Queued;
			}
			DateTime added = long.TryParse(c[ColAdded], out long unix) && unix > 0 ? FromUnixTime(unix) : DateTime.Now;
			string book = FindBook(c[ColPath]);
			DownloadOptions options = new DownloadOptions();
			if (!string.IsNullOrWhiteSpace(c[ColFolder]))
			{
				options.OutputFolder = c[ColFolder];
			}
			return new DownloadJob.Saved
			{
				Id = Guid.NewGuid(),
				Url = url,
				Title = string.IsNullOrWhiteSpace(c[ColTitle]) ? url : c[ColTitle],
				Site = string.IsNullOrWhiteSpace(c[ColModule]) ? c[ColSiteName] : c[ColModule],
				Status = status,
				StatusText = status == DownloadStatus.Completed ? "Done" : statusText,
				Error = error,
				Progress = status == DownloadStatus.Completed ? 1f : 0f,
				Added = added,
				OutputFiles = status == DownloadStatus.Completed && book != null ? new[] { book } : new string[0],
				Log = string.Empty,
				Options = options
			};
		}

		// The list stores a download's path without its extension
		public static string FindBook(string path)
		{
			if (string.IsNullOrWhiteSpace(path))
			{
				return null;
			}
			try
			{
				string p = path.Trim().TrimEnd('\\', '/');
				if (File.Exists(p))
				{
					return p;
				}
				foreach (string ext in bookExtensions)
				{
					if (File.Exists(p + ext))
					{
						return p + ext;
					}
				}
				return Directory.Exists(p) ? p : null;
			}
			catch (Exception)
			{
				return null;
			}
		}

		private static string[] ToColumns(DownloadJob.Saved job)
		{
			string[] c = Enumerable.Repeat(string.Empty, Columns).ToArray();
			string host = UrlUtility.Host(job.Url) ?? string.Empty;
			string book = job.OutputFiles?.FirstOrDefault(f => !string.IsNullOrEmpty(f));
			c[ColTitle] = job.Title;
			c[ColChapters] = "N/A";
			c[ColUrl] = job.Url;
			c[ColFavicon] = host.Length > 0 ? new Uri(job.Url).GetLeftPart(UriPartial.Authority) + "/favicon.ico" : string.Empty;
			c[ColWebsite] = host;
			c[ColSiteName] = job.Site ?? host;
			c[ColFolder] = job.Options?.OutputFolder ?? (book != null ? Path.GetDirectoryName(book) : string.Empty);
			c[ColChapterProgress] = "N/A";
			c[ColStatus] = HDoujinStatus(job);
			c[ColModule] = job.Site ?? host;
			c[ColPath] = book == null ? string.Empty : Directory.Exists(book) ? book + "\\" : Path.Combine(Path.GetDirectoryName(book) ?? string.Empty, Path.GetFileNameWithoutExtension(book));
			c[ColAdded] = UnixTime(job.Added).ToString(CultureInfo.InvariantCulture);
			c[ColFlag1] = "False";
			c[ColFlag2] = "False";
			c[ColAdult] = "Unknown";
			try
			{
				if (book != null && File.Exists(book))
				{
					c[ColSize] = new FileInfo(book).Length.ToString(CultureInfo.InvariantCulture);
				}
			}
			catch (Exception)
			{
			}
			return c;
		}

		private static string HDoujinStatus(DownloadJob.Saved job)
		{
			switch (job.Status)
			{
				case DownloadStatus.Completed:
					return "Completed";
				case DownloadStatus.Failed:
					return "Error (" + (string.IsNullOrWhiteSpace(job.Error) ? "Failed" : job.Error.Replace('(', '[').Replace(')', ']')) + ")";
				case DownloadStatus.Canceled:
					return "Stopped";
				case DownloadStatus.Running:
					return "Downloading";
				default:
					return "Queued";
			}
		}

		#endregion

		#region HDoujin Downloader import

		public class ImportResult
		{
			public List<DownloadJob.Saved> Jobs { get; } = new List<DownloadJob.Saved>();

			// url, file, title, date
			public List<Tuple<string, string, string, DateTime>> History { get; } = new List<Tuple<string, string, string, DateTime>>();

			public int HistoryWithoutFile { get; set; }
		}

		// Reads HDoujin Downloader's download list and history (its files aren't changed)
		public static ImportResult ReadHDoujin(string folder)
		{
			ImportResult result = new ImportResult();
			string list = Path.Combine(folder, "queue.manga");
			if (File.Exists(list))
			{
				result.Jobs.AddRange(ReadList(list));
			}
			Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (File.Exists(list))
			{
				foreach (string line in File.ReadAllLines(list, Encoding.UTF8).Skip(1))
				{
					string[] c = line.Split('\t');
					if (c.Length > ColPath && !string.IsNullOrEmpty(c[ColUrl]))
					{
						paths[c[ColUrl].Trim()] = c[ColPath];
					}
				}
			}
			string database = Path.Combine(folder, "database.db");
			if (File.Exists(database))
			{
				string cs = new SQLiteConnectionStringBuilder { DataSource = database, ReadOnly = true, Version = 3 }.ToString();
				using (SQLiteConnection c = new SQLiteConnection(cs))
				{
					c.Open();
					using (SQLiteCommand cmd = new SQLiteCommand("SELECT h.url, CAST(h.downloaded_on AS INTEGER), h.path, m.title FROM history h LEFT JOIN manga m ON m.url = h.url", c))
					using (SQLiteDataReader r = cmd.ExecuteReader())
					{
						while (r.Read())
						{
							string url = r.IsDBNull(0) ? null : Convert.ToString(r.GetValue(0));
							if (string.IsNullOrWhiteSpace(url))
							{
								continue;
							}
							DateTime date = DateTime.Now;
							if (!r.IsDBNull(1) && long.TryParse(Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture), out long unix))
							{
								date = FromUnixTime(unix);
							}
							// HDoujin's history keeps the title in "path"; the file is in the download list
							string title = r.IsDBNull(3) ? (r.IsDBNull(2) ? null : Convert.ToString(r.GetValue(2))) : Convert.ToString(r.GetValue(3));
							string file = paths.TryGetValue(url, out string p) ? FindBook(p) : null;
							if (file == null && !r.IsDBNull(2))
							{
								file = FindBook(Convert.ToString(r.GetValue(2)));
							}
							if (file == null)
							{
								result.HistoryWithoutFile++;
							}
							result.History.Add(Tuple.Create(url, file, title, date));
						}
					}
				}
			}
			return result;
		}

		#endregion
	}
}
