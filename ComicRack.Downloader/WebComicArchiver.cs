using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using cYo.Projects.ComicRack.Engine.IO;
using SharpCompress.Archives;

namespace cYo.Projects.ComicRack.Downloader
{
	// Puts a webcomic's downloaded pages into its .cbw (see WebComicArchive), whichever downloader
	// fetched them
	public static class WebComicArchiver
	{
		private static readonly string[] imageExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".jxl", ".heic", ".tif", ".tiff" };

		// Pages downloaded by ComicRack itself (site modules, dosage, the browser extension)
		public static string AddImages(string archive, IList<string> images, GalleryInfo info, ChapterEntry chapter, DownloadOptions options, Action<string> log)
		{
			string episode = chapter?.Url ?? info?.Url;
			string title = FirstNonEmpty(chapter?.Title, chapter?.Chapter != null ? "Chapter " + chapter.Chapter : null, info?["Title"]);
			List<WebComicArchive.NewPage> pages = images.Select((file, i) => new WebComicArchive.NewPage
			{
				Source = options.PageSources.TryGetValue(DownloadOptions.SourceKey(file), out string url) ? url : PageKey(episode, i),
				Title = title,
				File = file
			}).ToList();
			Add(archive, pages, log);
			return archive;
		}

		// A finished book (CBZ, CBR, CB7 or a folder) from an outside downloader: its pages are
		// moved into the web comic and the book is deleted. Other files (PDF) are kept as they are.
		public static string MoveIntoArchive(string file, DownloadJob job)
		{
			string archive = job.Options.WebComicArchive;
			try
			{
				List<WebComicArchive.NewPage> pages = ReadBook(file, job.Url);
				if (pages == null)
				{
					job.WriteLog($"{Path.GetFileName(file)} can't go into the web comic (not an archive of images); kept as it is");
					return file;
				}
				if (pages.Count == 0)
				{
					job.WriteLog($"{Path.GetFileName(file)} has no pages; kept as it is");
					return file;
				}
				Add(archive, pages, job.WriteLog);
				if (Directory.Exists(file))
				{
					Directory.Delete(file, recursive: true);
				}
				else
				{
					File.Delete(file);
				}
				return archive;
			}
			catch (Exception e)
			{
				job.WriteLog($"Couldn't add {Path.GetFileName(file)} to the web comic: {e.Message}");
				return file;
			}
		}

		private static void Add(string archive, List<WebComicArchive.NewPage> pages, Action<string> log)
		{
			int added = WebComicArchive.AddPages(archive, pages);
			string name = Path.GetFileName(archive);
			if (added == pages.Count)
			{
				log?.Invoke($"Added {Plural(added, "page")} to the web comic {name}");
			}
			else
			{
				log?.Invoke($"Added {Plural(added, "page")} to the web comic {name} ({pages.Count - added} were already in it)");
			}
		}

		// null when the file isn't something whose pages can be read
		private static List<WebComicArchive.NewPage> ReadBook(string file, string episode)
		{
			if (Directory.Exists(file))
			{
				return Directory.GetFiles(file).Where(IsImage).OrderBy(f => f, NaturalComparer.Instance)
					.Select((f, i) => new WebComicArchive.NewPage { Source = PageKey(episode, i), File = f, Title = Path.GetFileName(file) }).ToList();
			}
			string ext = Path.GetExtension(file).ToLowerInvariant();
			if (ext != ".cbz" && ext != ".zip" && ext != ".cbr" && ext != ".rar" && ext != ".cb7" && ext != ".7z" && ext != ".cbt" && ext != ".tar")
			{
				return null;
			}
			string title = Path.GetFileNameWithoutExtension(file);
			using (IArchive a = ArchiveFactory.OpenArchive(file))
			{
				return a.Entries.Where(e => !e.IsDirectory && IsImage(e.Key)).OrderBy(e => e.Key, NaturalComparer.Instance)
					.Select((e, i) =>
					{
						using (MemoryStream ms = new MemoryStream())
						{
							e.WriteTo(ms);
							return new WebComicArchive.NewPage { Source = PageKey(episode, i), Data = ms.ToArray(), Extension = Path.GetExtension(e.Key), Title = title };
						}
					}).ToList();
			}
		}

		private static string PageKey(string episode, int index)
		{
			return string.IsNullOrEmpty(episode) ? null : episode + " #" + (index + 1);
		}

		private static bool IsImage(string name)
		{
			return imageExtensions.Contains(Path.GetExtension(name ?? string.Empty).ToLowerInvariant());
		}

		private static string FirstNonEmpty(params string[] values)
		{
			return values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
		}

		private static string Plural(int n, string word)
		{
			return n == 1 ? "1 " + word : n + " " + word + "s";
		}

		// "page2" before "page10"
		private class NaturalComparer : IComparer<string>
		{
			public static readonly NaturalComparer Instance = new NaturalComparer();

			public int Compare(string x, string y)
			{
				return StringComparer.OrdinalIgnoreCase.Compare(Pad(x), Pad(y));
			}

			private static string Pad(string s)
			{
				return System.Text.RegularExpressions.Regex.Replace(s ?? string.Empty, @"\d+", m => m.Value.PadLeft(10, '0'));
			}
		}
	}
}
