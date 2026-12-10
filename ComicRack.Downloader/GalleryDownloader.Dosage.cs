using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using cYo.Projects.ComicRack.Downloader.Webcomics;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;

namespace cYo.Projects.ComicRack.Downloader
{
	// Webcomic strips read with dosage's comic list (see DosageScraper)
	public partial class GalleryDownloader
	{
		// Strips per book when a whole webcomic is archived
		private const int StripsPerArchiveBook = 100;

		// Image URLs already in the web comic (.cbw) the strips go into; they aren't downloaded again
		private HashSet<string> storedImages;

		private bool TryDosage(ref string tempRoot)
		{
			if (!DosageLinks.TryParse(job.Url, out string pageUrl, out DosageComic comic, out bool archive))
			{
				if (DosageLinks.IsDosageLink(job.Url))
				{
					throw new ModuleException("This webcomic is no longer in ComicRack's dosage comic list");
				}
				return false;
			}
			job.Site = "dosage (" + comic.Family + ")";
			job.Title = comic.Title;
			tempRoot = Path.Combine(Path.GetTempPath(), "ComicRack-Downloads", job.Id.ToString("N"));
			Directory.CreateDirectory(tempRoot);
			// An honest user agent, as dosage sends its own
			session.UserAgent = DosageScraper.UserAgent;
			if (!string.IsNullOrEmpty(job.Options.WebComicArchive) && File.Exists(job.Options.WebComicArchive))
			{
				storedImages = cYo.Projects.ComicRack.Engine.IO.WebComicArchive.Sources(job.Options.WebComicArchive);
			}
			DosageScraper scraper = new DosageScraper(comic, session);
			GalleryInfo info = new GalleryInfo { Url = comic.Url, ModuleName = "dosage", AdultSite = comic.Adult };
			info.Fields["Title"] = comic.Title;
			info.Fields["Series"] = comic.Title;
			if (!string.IsNullOrEmpty(comic.Language))
			{
				info.Fields["Language"] = UrlUtility.LanguageName(comic.Language) ?? comic.Language;
			}
			try
			{
				if (archive)
				{
					DownloadArchive(scraper, info, tempRoot);
				}
				else
				{
					DownloadStrip(scraper, info, pageUrl, tempRoot);
				}
			}
			catch (WebcomicException e)
			{
				throw new ModuleException(e.Message);
			}
			return true;
		}

		private void DownloadStrip(DosageScraper scraper, GalleryInfo info, string pageUrl, string tempRoot)
		{
			job.StatusText = "Reading the strip";
			DosageStrip strip = scraper.Read(pageUrl, cancel, out _);
			if (strip.Images.Count == 0)
			{
				throw new ModuleException("No strip image was found on this page (the site may have changed)");
			}
			job.WriteLog($"{strip.Title}: {strip.Images.Count} image(s)");
			List<string> files = DownloadStripImages(strip, Path.Combine(tempRoot, "strip"), 0);
			if (files.Count == 0)
			{
				job.WriteLog("This strip is already in the web comic " + Path.GetFileName(job.Options.WebComicArchive));
				job.AddOutput(job.Options.WebComicArchive);
				return;
			}
			ChapterEntry chapter = new ChapterEntry { Url = strip.PageUrl, Title = DosageScraper.ShortTitle(scraper.Comic, strip) };
			job.StatusText = "Packing";
			string output = ComicPackager.Pack(files, info, chapter, job.Options);
			job.WriteLog("Saved " + output);
			job.AddOutput(output);
		}

		// Every strip from the newest back to the first, packed oldest first into books of
		// StripsPerArchiveBook strips. Canceling keeps the strips read so far.
		private void DownloadArchive(DosageScraper scraper, GalleryInfo info, string tempRoot)
		{
			job.StatusText = "Finding the newest strip";
			List<List<string>> strips = new List<List<string>>();
			bool reachedFirst = false;
			int alreadyStored = 0;
			try
			{
				int n = 0;
				string url = scraper.FindLatestUrl(cancel);
				HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				while (url != null && seen.Add(url))
				{
					cancel.ThrowIfCancellationRequested();
					DosageStrip strip;
					string prev;
					try
					{
						strip = scraper.Read(url, cancel, out prev);
					}
					catch (WebcomicException e) when (strips.Count > 0)
					{
						// Old comics often have a dead "previous" link somewhere: the archive ends there
						job.WriteLog($"Stopped at {url}: {e.Message}");
						break;
					}
					if (strip.Images.Count > 0)
					{
						n++;
						job.StatusText = $"Strip {n}: {strip.Title}";
						try
						{
							List<string> files = DownloadStripImages(strip, Path.Combine(tempRoot, n.ToString("D6")), 0);
							if (files.Count > 0)
							{
								strips.Add(files);
							}
							else
							{
								alreadyStored++;
							}
						}
						catch (Exception e) when (!(e is OperationCanceledException) && job.Options.SkipFailedPages)
						{
							job.WriteLog($"{strip.PageUrl}: {e.Message}");
						}
					}
					reachedFirst = prev == null;
					url = prev;
				}
			}
			catch (OperationCanceledException)
			{
				job.WriteLog($"Canceled after {strips.Count} strips; packing them");
				PackArchive(info, strips, tempRoot, partial: true);
				throw;
			}
			catch (Exception e) when (strips.Count > 0 && !(e is OperationCanceledException))
			{
				job.WriteLog($"Stopped after {strips.Count} strips: {e.Message}");
				PackArchive(info, strips, tempRoot, partial: true);
				throw;
			}
			if (strips.Count == 0 && alreadyStored > 0)
			{
				job.WriteLog($"All {alreadyStored} strips are already in the web comic {Path.GetFileName(job.Options.WebComicArchive)}");
				job.AddOutput(job.Options.WebComicArchive);
				return;
			}
			if (strips.Count == 0)
			{
				throw new ModuleException("No strips were found (the site may have changed)");
			}
			job.WriteLog((reachedFirst ? $"Read all {strips.Count} strips" : $"Read {strips.Count} strips")
				+ (alreadyStored > 0 ? $" ({alreadyStored} more were already in the web comic)" : string.Empty));
			PackArchive(info, strips, tempRoot, partial: false);
		}

		// strips are newest first
		private void PackArchive(GalleryInfo info, List<List<string>> strips, string tempRoot, bool partial)
		{
			if (strips.Count == 0)
			{
				return;
			}
			List<List<string>> oldestFirst = strips.AsEnumerable().Reverse().ToList();
			int books = (oldestFirst.Count + StripsPerArchiveBook - 1) / StripsPerArchiveBook;
			for (int b = 0; b < books; b++)
			{
				List<List<string>> part = oldestFirst.Skip(b * StripsPerArchiveBook).Take(StripsPerArchiveBook).ToList();
				int from = b * StripsPerArchiveBook + 1;
				int to = from + part.Count - 1;
				// Unique names inside the archive, in reading order
				string folder = Path.Combine(tempRoot, "book" + (b + 1).ToString("D4"));
				Directory.CreateDirectory(folder);
				List<string> files = new List<string>();
				foreach (string image in part.SelectMany(s => s))
				{
					string target = Path.Combine(folder, (files.Count + 1).ToString("D5") + Path.GetExtension(image));
					File.Move(image, target);
					files.Add(target);
				}
				ChapterEntry chapter = new ChapterEntry
				{
					Url = info.Url,
					Title = (partial ? "Newest strips " : "Strips ") + $"{from:D4}-{to:D4}",
					Chapter = (b + 1).ToString()
				};
				job.StatusText = $"Packing book {b + 1} of {books}";
				string output = ComicPackager.Pack(files, info, chapter, job.Options);
				job.WriteLog("Saved " + output);
				job.AddOutput(output);
			}
		}

		private List<string> DownloadStripImages(DosageStrip strip, string folder, int firstIndex)
		{
			Directory.CreateDirectory(folder);
			List<string> files = new List<string>();
			for (int i = 0; i < strip.Images.Count; i++)
			{
				if (storedImages != null && storedImages.Contains(strip.Images[i]))
				{
					continue;
				}
				PageRequest request = new PageRequest { Index = firstIndex + i, Url = strip.Images[i], Referer = strip.PageUrl };
				files.Add(DownloadImage(request, folder));
			}
			return files;
		}
	}
}
