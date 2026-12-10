using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using cYo.Common.Xml;
using ICSharpCode.SharpZipLib.Zip;

namespace cYo.Projects.ComicRack.Engine.IO
{
	// A web comic (.cbw) is either the plain XML recipe, or a ZIP archive that holds the recipe
	// (WebComic.xml) and the pages saved so far: pages/000001.jpg … plus index files
	// (pages/index-000001.txt, one per batch of added pages: "entry<TAB>source<TAB>title" lines).
	// Pages are only ever appended, so adding a page doesn't rewrite the archive.
	public static class WebComicArchive
	{
		public const string RecipeEntry = "WebComic.xml";

		private const string PageFolder = "pages/";

		private const string IndexPrefix = "pages/index-";

		public class StoredPage
		{
			public string Entry { get; set; }

			// Where the page came from: its image URL when known, otherwise the episode's link plus
			// the page number. Pages with a source already stored aren't added again.
			public string Source { get; set; }

			public string Title { get; set; }
		}

		public class NewPage
		{
			public string Source { get; set; }

			public string Title { get; set; }

			// The page's bytes, or the file to read them from
			public byte[] Data { get; set; }

			public string File { get; set; }

			// Image type, such as ".jpg"; taken from File or the bytes when empty
			public string Extension { get; set; }
		}

		private class CachedIndex
		{
			public long Length;

			public DateTime Written;

			public List<StoredPage> Pages;
		}

		private static readonly Dictionary<string, object> locks = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

		private static readonly Dictionary<string, CachedIndex> indexCache = new Dictionary<string, CachedIndex>(StringComparer.OrdinalIgnoreCase);

		// Held while the archive is read or changed, so pages added by a download and pages saved
		// while reading don't collide
		public static object LockFor(string file)
		{
			string key = Path.GetFullPath(file);
			lock (locks)
			{
				if (!locks.TryGetValue(key, out object o))
				{
					locks[key] = o = new object();
				}
				return o;
			}
		}

		public static bool IsArchive(string file)
		{
			try
			{
				using (FileStream s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
				{
					return s.ReadByte() == 'P' && s.ReadByte() == 'K';
				}
			}
			catch (Exception)
			{
				return false;
			}
		}

		public static WebComic LoadRecipe(string file)
		{
			lock (LockFor(file))
			{
				if (!IsArchive(file))
				{
					return XmlUtility.Load<WebComic>(file);
				}
				using (ZipFile zip = OpenRead(file))
				{
					ZipEntry entry = zip.GetEntry(RecipeEntry);
					if (entry == null)
					{
						return new WebComic();
					}
					using (Stream s = zip.GetInputStream(entry))
					{
						return (WebComic)XmlUtility.Load(s, typeof(WebComic), compressed: false);
					}
				}
			}
		}

		// Writes the recipe; the pages of an archive are kept
		public static void SaveRecipe(string file, WebComic comic)
		{
			lock (LockFor(file))
			{
				byte[] xml;
				using (MemoryStream ms = new MemoryStream())
				{
					XmlUtility.Store(ms, comic, compressed: false);
					xml = ms.ToArray();
				}
				if (!File.Exists(file) || !IsArchive(file))
				{
					Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
					WriteAllBytesSafely(file, xml);
					return;
				}
				// Replacing an entry rewrites the archive; done on a copy so a failure loses nothing
				string temp = file + ".tmp";
				File.Copy(file, temp, overwrite: true);
				using (ZipFile zip = new ZipFile(temp))
				{
					zip.BeginUpdate();
					zip.Add(new BytesSource(xml), RecipeEntry, CompressionMethod.Deflated);
					zip.CommitUpdate();
				}
				ReplaceFile(temp, file);
			}
		}

		public static List<StoredPage> Pages(string file)
		{
			lock (LockFor(file))
			{
				FileInfo fi = new FileInfo(file);
				if (!fi.Exists || !IsArchive(file))
				{
					return new List<StoredPage>();
				}
				string key = fi.FullName;
				if (indexCache.TryGetValue(key, out CachedIndex cached) && cached.Length == fi.Length && cached.Written == fi.LastWriteTimeUtc)
				{
					return cached.Pages.ToList();
				}
				List<StoredPage> pages = new List<StoredPage>();
				using (ZipFile zip = OpenRead(file))
				{
					foreach (ZipEntry entry in zip.Cast<ZipEntry>().Where(e => e.IsFile && e.Name.StartsWith(IndexPrefix, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
					{
						using (StreamReader r = new StreamReader(zip.GetInputStream(entry), Encoding.UTF8))
						{
							string line;
							while ((line = r.ReadLine()) != null)
							{
								string[] parts = line.Split('\t');
								if (parts[0].Length > 0 && zip.GetEntry(PageFolder + parts[0]) != null)
								{
									pages.Add(new StoredPage
									{
										Entry = PageFolder + parts[0],
										Source = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null,
										Title = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null
									});
								}
							}
						}
					}
				}
				indexCache[key] = new CachedIndex { Length = fi.Length, Written = fi.LastWriteTimeUtc, Pages = pages };
				return pages.ToList();
			}
		}

		public static HashSet<string> Sources(string file)
		{
			return new HashSet<string>(Pages(file).Where(p => p.Source != null).Select(p => p.Source), StringComparer.OrdinalIgnoreCase);
		}

		public static byte[] ReadPage(string file, string entryName)
		{
			lock (LockFor(file))
			{
				using (ZipFile zip = OpenRead(file))
				{
					ZipEntry entry = zip.GetEntry(entryName);
					if (entry == null)
					{
						return null;
					}
					using (Stream s = zip.GetInputStream(entry))
					using (MemoryStream ms = new MemoryStream())
					{
						s.CopyTo(ms);
						return ms.ToArray();
					}
				}
			}
		}

		// Appends the pages whose source isn't stored yet (a plain XML web comic becomes an archive
		// first). Returns how many were added.
		public static int AddPages(string file, IEnumerable<NewPage> newPages)
		{
			lock (LockFor(file))
			{
				List<StoredPage> stored = Pages(file);
				HashSet<string> sources = new HashSet<string>(stored.Where(p => p.Source != null).Select(p => p.Source), StringComparer.OrdinalIgnoreCase);
				List<NewPage> pages = new List<NewPage>();
				foreach (NewPage p in newPages)
				{
					if (p.Source == null || sources.Add(p.Source))
					{
						pages.Add(p);
					}
				}
				if (pages.Count == 0)
				{
					return 0;
				}
				if (!File.Exists(file) || !IsArchive(file))
				{
					ConvertToArchive(file);
				}
				int next = NextNumber(file);
				StringBuilder index = new StringBuilder();
				using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
				using (ZipFile zip = new ZipFile(fs))
				{
					zip.IsStreamOwner = false;
					zip.BeginUpdate(new DiskArchiveStorage(zip, FileUpdateMode.Direct));
					foreach (NewPage p in pages)
					{
						byte[] data = p.Data ?? File.ReadAllBytes(p.File);
						string ext = Extension(p, data);
						string name = next.ToString("D6") + ext;
						next++;
						zip.Add(new BytesSource(data), PageFolder + name, CompressionMethod.Stored);
						index.Append(name).Append('\t').Append(Clean(p.Source)).Append('\t').Append(Clean(p.Title)).Append('\n');
					}
					zip.Add(new BytesSource(Encoding.UTF8.GetBytes(index.ToString())), IndexPrefix + next.ToString("D6") + ".txt", CompressionMethod.Deflated);
					zip.CommitUpdate();
				}
				return pages.Count;
			}
		}

		private static int NextNumber(string file)
		{
			int max = 0;
			using (ZipFile zip = OpenRead(file))
			{
				foreach (ZipEntry e in zip)
				{
					if (e.Name.StartsWith(PageFolder, StringComparison.OrdinalIgnoreCase) && int.TryParse(Path.GetFileNameWithoutExtension(e.Name).Replace("index-", string.Empty), out int n))
					{
						max = Math.Max(max, n);
					}
				}
			}
			return max + 1;
		}

		private static void ConvertToArchive(string file)
		{
			byte[] xml = null;
			if (File.Exists(file))
			{
				xml = File.ReadAllBytes(file);
			}
			else
			{
				using (MemoryStream ms = new MemoryStream())
				{
					XmlUtility.Store(ms, new WebComic(), compressed: false);
					xml = ms.ToArray();
				}
			}
			string temp = file + ".tmp";
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
			using (ZipOutputStream zos = new ZipOutputStream(File.Create(temp)))
			{
				zos.PutNextEntry(new ZipEntry(RecipeEntry) { DateTime = DateTime.Now });
				zos.Write(xml, 0, xml.Length);
				zos.CloseEntry();
			}
			ReplaceFile(temp, file);
		}

		private static ZipFile OpenRead(string file)
		{
			return new ZipFile(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
		}

		private static void WriteAllBytesSafely(string file, byte[] data)
		{
			string temp = file + ".tmp";
			File.WriteAllBytes(temp, data);
			ReplaceFile(temp, file);
		}

		private static void ReplaceFile(string temp, string file)
		{
			if (File.Exists(file))
			{
				File.Replace(temp, file, null);
			}
			else
			{
				File.Move(temp, file);
			}
		}

		private static string Clean(string s)
		{
			return (s ?? string.Empty).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
		}

		private static string Extension(NewPage p, byte[] data)
		{
			string ext = p.Extension ?? (p.File != null ? Path.GetExtension(p.File) : null);
			if (!string.IsNullOrEmpty(ext) && ext.Length <= 5)
			{
				return ext.StartsWith(".") ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
			}
			if (data.Length > 3 && data[0] == 0x89 && data[1] == 'P')
			{
				return ".png";
			}
			if (data.Length > 3 && data[0] == 'G' && data[1] == 'I')
			{
				return ".gif";
			}
			if (data.Length > 11 && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
			{
				return ".webp";
			}
			return ".jpg";
		}

		private class BytesSource : IStaticDataSource
		{
			private readonly byte[] data;

			public BytesSource(byte[] data)
			{
				this.data = data;
			}

			public Stream GetSource()
			{
				return new MemoryStream(data, writable: false);
			}
		}
	}
}
