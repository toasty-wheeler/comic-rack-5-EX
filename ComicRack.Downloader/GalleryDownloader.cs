using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MoonSharp.Interpreter;

namespace cYo.Projects.ComicRack.Downloader
{
	public class GalleryInfo
	{
		public Dictionary<string, string> Fields { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		public string Url { get; set; }

		public string ModuleName { get; set; }

		public bool AdultSite { get; set; }

		public string this[string key] => Fields.TryGetValue(key, out string v) ? v : string.Empty;
	}

	public class ChapterEntry
	{
		public string Url { get; set; }

		public string Title { get; set; }

		public string Volume { get; set; }

		public string Chapter { get; set; }

		public string Language { get; set; }

		// The file this chapter was downloaded to before, if it is still there
		public string DownloadedTo { get; set; }
	}

	internal class PageRequest
	{
		public int Index { get; set; }

		public string Url { get; set; }

		public string Referer { get; set; }

		public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		public List<string> BackupUrls { get; } = new List<string>();

		public string FileExtensionHint { get; set; }
	}

	// Runs one download job: executes the site module (GetInfo / GetChapters / GetPages),
	// downloads the images and packs every gallery or chapter into the selected format.
	public partial class GalleryDownloader
	{
		private readonly ModuleCatalog catalog;

		private readonly DownloadJob job;

		private readonly HttpSession session = new HttpSession();

		private CancellationToken cancel;

		// No site module matched; the generic module is used
		private bool isGeneric;

		// Queues a gallery found on a tag or search page; false if it was downloaded before
		public Func<string, bool> Enqueue { get; set; }

		public DownloadHistory History { get; set; }

		public Func<string, string> GetSetting { get; set; }

		// Lets the user pick chapters of a series; returns the chapters to download
		public Func<DownloadJob, GalleryInfo, IList<ChapterEntry>, IList<ChapterEntry>> SelectChapters { get; set; }

		public GalleryDownloader(ModuleCatalog catalog, DownloadJob job)
		{
			this.catalog = catalog;
			this.job = job;
		}

		public void Run()
		{
			cancel = job.Cancellation.Token;
			string tempRoot = null;
			try
			{
				job.StatusText = "Starting";
				// Webcomic strips from dosage's comic list
				if (TryDosage(ref tempRoot))
				{
					Complete();
					return;
				}
				// GoComics and GetComics only answer browsers: the extension downloads them
				if (BrowserSites.Find(job.Url) is string browserSite)
				{
					job.Site = browserSite;
					throw new ModuleException(string.Format(BrowserSites.NeedsBrowserMessage, browserSite));
				}
				bool chapterLink = job.Url.Contains(MangaDownloaderTool.ChapterFragment);
				SiteInfo site = chapterLink ? null : catalog.FindSite(job.Url);
				// No working module (ReadComicOnline's is closed source): comics-downloader, when installed
				if (site == null && !chapterLink && TryComicsDownloader())
				{
					Complete();
					return;
				}
				// No working module: manga-downloader, when installed, before the generic module
				if (site == null && (chapterLink || MangaDownloaderTool.IsAvailable) && TryMangaDownloader())
				{
					Complete();
					return;
				}
				if (site == null && catalog.FindEncryptedModule(job.Url) is string encrypted)
				{
					job.Site = encrypted;
					throw new ModuleException($"{UrlUtility.Host(job.Url)} is not supported: its module ({encrypted}) uses closed-source code that only HDoujin Downloader can run");
				}
				string moduleFile = site?.ModuleFile ?? catalog.GenericModuleFile;
				if (moduleFile == null)
				{
					throw new ModuleException("No module supports this website");
				}
				isGeneric = site == null;
				try
				{
					RunModule(site, moduleFile, ref tempRoot);
				}
				catch (Exception e) when ((e is ModuleException || e is InterpreterException) && site != null && job.OutputFiles.Length == 0
					&& !cancel.IsCancellationRequested && (MangaDownloaderTool.IsAvailable || ComicsDownloaderCanTry(job.Url)))
				{
					// A broken module (the site changed): comics-downloader or manga-downloader may still know the site
					job.WriteLog($"The {job.Site} module failed: {FirstLine(e.Message)}");
					if (!TryComicsDownloader() && !(MangaDownloaderTool.IsAvailable && TryMangaDownloader()))
					{
						throw;
					}
				}
				Complete();
			}
			catch (Exception e) when (e is OperationCanceledException || cancel.IsCancellationRequested)
			{
				job.StatusText = "Canceled";
				job.Status = DownloadStatus.Canceled;
			}
			catch (Exception e)
			{
				string message = e is ModuleException || e is InterpreterException ? e.Message : e.GetType().Name + ": " + e.Message;
				job.Error = message;
				job.WriteLog("Error: " + ((e as ModuleException)?.Details ?? (e is ModuleException || e is InterpreterException ? message : e.ToString())));
				job.StatusText = "Failed: " + FirstLine(message);
				job.Status = DownloadStatus.Failed;
			}
			finally
			{
				if (tempRoot != null)
				{
					try
					{
						Directory.Delete(tempRoot, recursive: true);
					}
					catch (Exception)
					{
					}
				}
			}
		}

		private void Complete()
		{
			if (job.Status == DownloadStatus.Completed)
			{
				// Tag and search pages set their own result (galleries queued)
				return;
			}
			job.Progress = 1f;
			job.StatusText = job.OutputFiles.Length == 1 ? "Done" : $"Done ({job.OutputFiles.Length} files)";
			job.Status = DownloadStatus.Completed;
		}

		// Downloads with a HDoujin module (or the generic one when site is null)
		private void RunModule(SiteInfo site, string moduleFile, ref string tempRoot)
		{
			{
				job.Site = site?.Name ?? "Generic";
				job.WriteLog($"Using module {Path.GetFileName(moduleFile)} for {UrlUtility.Host(job.Url)}");

				int enqueued = 0;
				ModuleScript script = new ModuleScript(catalog, moduleFile, session)
				{
					Cancel = cancel,
					Log = job.WriteLog,
					GetSetting = name => GetSetting?.Invoke(name) ?? DefaultSetting(name),
					Enqueue = url =>
					{
						if (Enqueue == null || Enqueue(url))
						{
							enqueued++;
							job.WriteLog("Queued " + url);
						}
						else
						{
							job.WriteLog("Skipped " + url + " (already downloaded or in the list)");
						}
					}
				};
				script.Register();
				string moduleName = script.SelectModule(UrlUtility.Host(job.Url));
				if (moduleName != null && site != null)
				{
					job.Site = moduleName;
				}

				job.StatusText = "Reading gallery information";
				script.Call("__reset_lists");
				script.Begin(job.Url);
				script.CallIfDefined("GetInfo");
				GalleryInfo info = ExportInfo(script);
				info.Url = job.Url;
				info.ModuleName = job.Site;
				info.AdultSite = site?.Adult ?? false;
				if (!string.IsNullOrWhiteSpace(info["Title"]))
				{
					job.Title = info["Title"];
				}
				if (IsTrue(info["Ignore"]))
				{
					// Tag/search/favorites pages: the module queued the galleries it found
					job.Progress = 1f;
					job.StatusText = enqueued > 0 ? $"Queued {enqueued} galleries" : "Nothing to download";
					job.Status = DownloadStatus.Completed;
					return;
				}

				List<ChapterEntry> chapters = new List<ChapterEntry>();
				Exception chapterError = null;
				try
				{
					if (script.CallIfDefined("GetChapters"))
					{
						chapters = ExportChapters(script);
					}
				}
				catch (Exception e) when (!(e is OperationCanceledException) && !cancel.IsCancellationRequested && script.Has("GetPages"))
				{
					// Some modules read the series' chapter list even on a chapter page (e.g. Tapas
					// episode links) and fail; the page itself may still be downloadable
					chapterError = e;
					job.WriteLog("Reading the chapter list failed, downloading the page as one chapter: " + FirstLine(e.Message));
				}
				if (!script.Has("GetPages"))
				{
					throw new ModuleException("The module can't download pages from this URL");
				}

				tempRoot = Path.Combine(Path.GetTempPath(), "ComicRackDownloads", job.Id.ToString("N"));
				if (chapters.Count == 0)
				{
					string existing = job.Force ? null : ComicPackager.FindExisting(info, null, job.Options);
					if (existing != null)
					{
						Skip("Already downloaded: " + existing);
						return;
					}
					try
					{
						DownloadGallery(script, info, null, job.Url, tempRoot, 0f, 1f);
					}
					catch (ModuleException) when (chapterError != null)
					{
						// Neither worked: the chapter list's error says more
						System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(chapterError).Throw();
					}
				}
				else
				{
					job.WriteLog($"Found {chapters.Count} chapters");
					job.IsSeries = true;
					foreach (ChapterEntry c in chapters)
					{
						c.DownloadedTo = History?.Find(c.Url)?.Path ?? ComicPackager.FindExisting(info, c, job.Options);
					}
					int downloaded = chapters.Count(c => c.DownloadedTo != null);
					if (downloaded > 0)
					{
						job.WriteLog($"{downloaded} of them were downloaded before");
					}
					if (SelectChapters != null && chapters.Count > 1)
					{
						// The chapter list leaves chapters downloaded before unticked; what the user ticks is downloaded
						job.StatusText = "Waiting for chapter selection";
						// null: the user canceled; empty: nothing new to download
						IList<ChapterEntry> selected = SelectChapters(job, info, chapters);
						if (selected == null || (selected.Count == 0 && downloaded == 0))
						{
							throw new OperationCanceledException();
						}
						chapters = selected.ToList();
						if (chapters.Count == 0)
						{
							Skip("All chapters were downloaded before");
							return;
						}
					}
					else
					{
						// Chapters already there are always skipped, so a series can be downloaded again for its new chapters
						chapters = chapters.Where(c => c.DownloadedTo == null).ToList();
						if (chapters.Count == 0)
						{
							Skip(downloaded == 1 ? "Already downloaded" : "All chapters were downloaded before");
							return;
						}
					}
					for (int i = 0; i < chapters.Count; i++)
					{
						job.StatusText = $"Chapter {i + 1} of {chapters.Count}";
						DownloadGallery(script, info, chapters[i], chapters[i].Url, Path.Combine(tempRoot, i.ToString()), (float)i / chapters.Count, 1f / chapters.Count);
					}
				}
			}
		}

		// Downloads with manga-downloader. False when it doesn't know the site.
		private bool TryMangaDownloader()
		{
			string url = MangaDownloaderTool.SplitChapterLink(job.Url, out string linkedChapter);
			if (!MangaDownloaderTool.IsAvailable)
			{
				if (linkedChapter != null)
				{
					throw new ModuleException("This episode is downloaded with manga-downloader, which isn't installed (Downloads tab: Get manga-downloader)");
				}
				return false;
			}
			string host = UrlUtility.Host(url);
			job.Site = "manga-downloader";
			job.StatusText = "Reading the chapter list";
			job.WriteLog($"Using manga-downloader for {host}");
			MangaDownloaderTool.Listing listing;
			try
			{
				listing = MangaDownloaderTool.List(url, cancel);
			}
			catch (MangaDownloaderTool.NotRecognizedException)
			{
				job.WriteLog("manga-downloader doesn't support this site either");
				return false;
			}
			catch (MangaDownloaderTool.ToolException e)
			{
				throw new ModuleException(e.Message) { Details = e.Details };
			}
			if (!string.IsNullOrWhiteSpace(listing.Grabber))
			{
				job.Site = "manga-downloader (" + listing.Grabber + ")";
			}
			if (!string.IsNullOrWhiteSpace(listing.Title))
			{
				job.Title = listing.Title;
			}
			List<MangaDownloaderTool.ListedChapter> available = listing.Chapters.Where(c => !c.Locked).ToList();
			int locked = listing.Chapters.Count - available.Count;
			job.WriteLog($"Found {available.Count} chapters" + (locked > 0 ? $" ({locked} locked, skipped)" : string.Empty));

			string selection = linkedChapter;
			int expected = linkedChapter != null ? 1 : Math.Max(1, available.Count);
			MangaDownloaderTool.RunResult RunDownload(string chapters, string answer)
			{
				List<string> args = new List<string> { "-o", job.Options.OutputFolder, "--series-folder", "-f", FormatArgument(job.Options.Format), url };
				if (chapters != null)
				{
					args.Add(chapters);
				}
				int saved = 0;
				job.StatusText = "Downloading";
				return MangaDownloaderTool.Run(args, answer, line =>
				{
					if (string.IsNullOrWhiteSpace(line))
					{
						return;
					}
					job.WriteLog(line.TrimEnd());
					string text = line.Trim();
					if (text.StartsWith("- saved file", StringComparison.OrdinalIgnoreCase))
					{
						string file = text.Substring("- saved file".Length).Trim();
						if (File.Exists(file) || Directory.Exists(file))
						{
							job.AddOutput(file);
						}
						saved++;
						job.Progress = Math.Min(0.99f, (float)saved / Math.Max(saved, expected));
					}
					else if (text.StartsWith("downloading ", StringComparison.OrdinalIgnoreCase) && text.EndsWith("..."))
					{
						job.StatusText = "Downloading " + text.Substring(12, text.Length - 15);
					}
				}, cancel);
			}

			MangaDownloaderTool.RunResult r;
			if (selection != null)
			{
				r = RunDownload(selection, null);
			}
			else if (SelectChapters == null || available.Count <= 1)
			{
				// No chapter given: a chapter link downloads that chapter, a series link asks
				// whether to download all of it, which is answered with yes
				r = RunDownload(null, "y\n");
			}
			else
			{
				// A chapter link downloads that chapter right away; a series link asks whether to
				// download all of it. That is answered with no, and the user picks chapters instead.
				expected = 1;
				r = RunDownload(null, "n\n");
				if (job.OutputFiles.Length == 0 && (r.Output + r.Errors).IndexOf("Do you want to download all", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					GalleryInfo info = new GalleryInfo { Url = url, ModuleName = job.Site };
					info.Fields["Title"] = listing.Title ?? string.Empty;
					List<ChapterEntry> entries = available.Select(c => new ChapterEntry
					{
						Url = url + MangaDownloaderTool.ChapterFragment + c.NumberText,
						Title = string.IsNullOrWhiteSpace(c.Title) ? "Chapter " + c.NumberText : c.Title,
						Chapter = c.NumberText,
						Volume = c.Volume > 0 ? c.Volume.ToString() : null,
						Language = c.Language
					}).ToList();
					job.StatusText = "Waiting for chapter selection";
					List<ChapterEntry> picked = SelectChapters(job, info, entries)?.ToList() ?? new List<ChapterEntry>();
					if (picked.Count == 0)
					{
						throw new OperationCanceledException();
					}
					// Chapters are chosen by number
					selection = picked.Count == entries.Count ? "all" : string.Join(",", picked.Select(c => c.Chapter).Distinct());
					expected = picked.Count;
					r = RunDownload(selection, null);
				}
			}
			if (r.ExitCode != 0)
			{
				Exception e = MangaDownloaderTool.ErrorOf(r);
				if (e is MangaDownloaderTool.NotRecognizedException)
				{
					return false;
				}
				if (job.OutputFiles.Length > 0)
				{
					job.WriteLog($"manga-downloader stopped after {job.OutputFiles.Length} files: {e.Message}");
				}
				throw new ModuleException(e.Message) { Details = (e as MangaDownloaderTool.ToolException)?.Details };
			}
			if (job.OutputFiles.Length == 0)
			{
				throw new ModuleException("manga-downloader saved no files") { Details = (r.Output + r.Errors).Trim() };
			}
			if (job.Options.Format == OutputFormat.Cb7 || job.Options.Format == OutputFormat.Cbt)
			{
				job.WriteLog("manga-downloader can't write CB7 or CBT; the files were saved as CBZ");
			}
			return true;
		}

		private static string FormatArgument(OutputFormat format)
		{
			switch (format)
			{
				case OutputFormat.Pdf:
					return "pdf";
				case OutputFormat.Folder:
					return "raw";
				default:
					return "cbz";
			}
		}

		private void Skip(string message)
		{
			job.WriteLog(message + ". Use Retry to download it again.");
			job.IsSkipped = true;
			job.Progress = 1f;
			job.StatusText = message;
			job.Status = DownloadStatus.Completed;
		}

		private void DownloadGallery(ModuleScript script, GalleryInfo info, ChapterEntry chapter, string url, string tempFolder, float progressStart, float progressRange)
		{
			script.Call("__reset_pages");
			script.Begin(url);
			script.Call("GetPages");
			int count = (int)script.Call("__page_count").Number;
			if (count == 0)
			{
				throw new ModuleException("No pages found" + (chapter != null ? " in chapter " + chapter.Title : string.Empty));
			}
			job.WriteLog($"{(chapter != null ? chapter.Title + ": " : string.Empty)}{count} pages");
			Directory.CreateDirectory(tempFolder);
			if (chapter == null)
			{
				job.StatusText = $"Downloading {count} pages";
			}

			string[] files = new string[count];
			int done = 0;
			int failed = 0;
			List<Task> tasks = new List<Task>();
			using (SemaphoreSlim slots = new SemaphoreSlim(Math.Max(1, job.Options.ParallelImages)))
			{
				for (int i = 0; i < count; i++)
				{
					cancel.ThrowIfCancellationRequested();
					// The script isn't thread safe: resolve page URLs here, download in parallel
					PageRequest request = ExportPage(script.Call("__prepare_page", i + 1).Table, i, url);
					slots.Wait(cancel);
					tasks.Add(Task.Run(() =>
					{
						try
						{
							files[request.Index] = DownloadImage(request, tempFolder);
						}
						catch (OperationCanceledException)
						{
						}
						catch (Exception e)
						{
							Interlocked.Increment(ref failed);
							job.WriteLog($"Page {request.Index + 1} failed: {e.Message}");
						}
						finally
						{
							slots.Release();
							int n = Interlocked.Increment(ref done);
							job.Progress = progressStart + progressRange * 0.95f * n / count;
						}
					}));
				}
				Task.WaitAll(tasks.ToArray());
			}
			cancel.ThrowIfCancellationRequested();
			if (failed > 0 && !job.Options.SkipFailedPages)
			{
				throw new ModuleException($"{failed} of {count} pages could not be downloaded");
			}
			if (isGeneric)
			{
				// The generic module takes every image on the page; without a site module that is
				// usually thumbnails, logos and icons, which must not become a "finished" book
				int before = files.Count(f => f != null);
				for (int i = 0; i < files.Length; i++)
				{
					if (files[i] != null && IsSmallImage(files[i]))
					{
						files[i] = null;
					}
				}
				int kept = files.Count(f => f != null);
				if (kept < before)
				{
					job.WriteLog($"Skipped {before - kept} small images (thumbnails or icons)");
				}
				if (kept == 0)
				{
					throw new ModuleException($"{UrlUtility.Host(url)} is not supported: there is no module for this site, and the page has no full-size images");
				}
			}

			job.StatusText = "Packing";
			string output = ComicPackager.Pack(files.Where(f => f != null).ToList(), info, chapter, job.Options, job.WriteLog);
			job.WriteLog("Saved " + output);
			History?.Add(url, output, chapter != null ? job.Title + " - " + (chapter.Title ?? chapter.Chapter) : job.Title);
			job.AddOutput(output);
			job.Progress = progressStart + progressRange;
			try
			{
				Directory.Delete(tempFolder, recursive: true);
			}
			catch (Exception)
			{
			}
		}

		private static bool IsSmallImage(string file)
		{
			try
			{
				using (FileStream fs = File.OpenRead(file))
				using (System.Drawing.Image image = System.Drawing.Image.FromStream(fs, false, false))
				{
					return Math.Max(image.Width, image.Height) < 400;
				}
			}
			catch (Exception)
			{
				// Formats GDI+ can't read (WebP, AVIF): judge by size
				return new FileInfo(file).Length < 20 * 1024;
			}
		}

		private string DownloadImage(PageRequest request, string folder)
		{
			List<string> urls = new List<string> { request.Url };
			urls.AddRange(request.BackupUrls);
			Exception last = null;
			foreach (string url in urls.Where(u => !string.IsNullOrWhiteSpace(u)))
			{
				for (int attempt = 0; attempt <= job.Options.Retries; attempt++)
				{
					cancel.ThrowIfCancellationRequested();
					try
					{
						byte[] data;
						string contentType = null;
						if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
						{
							data = DecodeDataUrl(url, out contentType);
						}
						else
						{
							Dictionary<string, string> headers = new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase);
							if (!headers.ContainsKey("Accept"))
							{
								headers["Accept"] = "image/avif,image/webp,image/apng,image/*,*/*;q=0.8";
							}
							HttpResult r = session.Send("GET", url, headers, null, null, request.Referer, true, cancel);
							if (!r.IsSuccess)
							{
								throw new IOException($"HTTP {r.StatusCode} {r.StatusDescription}");
							}
							data = r.Data;
							contentType = r.ContentType;
						}
						string ext = ImageType.GetExtension(data, contentType, request.FileExtensionHint ?? url);
						if (ext == null)
						{
							throw new IOException("Not an image (" + (contentType ?? "unknown type") + ")");
						}
						string file = Path.Combine(folder, (request.Index + 1).ToString("D4") + ext);
						File.WriteAllBytes(file, data);
						job.Options.RecordSource(file, url);
						return file;
					}
					catch (OperationCanceledException)
					{
						throw;
					}
					catch (Exception e)
					{
						last = e;
						if (attempt < job.Options.Retries)
						{
							cancel.WaitHandle.WaitOne(500 * (attempt + 1));
						}
					}
				}
			}
			throw last ?? new IOException("No image URL");
		}

		private static byte[] DecodeDataUrl(string url, out string contentType)
		{
			int comma = url.IndexOf(',');
			string header = url.Substring(5, comma - 5);
			contentType = header.Split(';')[0];
			string payload = url.Substring(comma + 1);
			return header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(payload) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
		}

		internal static GalleryInfo ExportInfo(ModuleScript script)
		{
			GalleryInfo info = new GalleryInfo();
			foreach (TablePair p in script.Call("__export_info").Table.Pairs)
			{
				info.Fields[p.Key.String] = p.Value.ToPrintString().Trim();
			}
			return info;
		}

		internal static List<ChapterEntry> ExportChapters(ModuleScript script)
		{
			return script.Call("__export_chapters").Table.Values.Select(v => new ChapterEntry
			{
				Url = v.Table.Get("Url").ToPrintString(),
				Title = v.Table.Get("Title").ToPrintString().Trim(),
				Volume = v.Table.Get("Volume").ToPrintString(),
				Chapter = v.Table.Get("Chapter").ToPrintString(),
				Language = v.Table.Get("Language").ToPrintString()
			}).Where(c => !string.IsNullOrWhiteSpace(c.Url)).ToList();
		}

		internal static PageRequest ExportPage(Table t, int index, string pageUrl)
		{
			PageRequest r = new PageRequest
			{
				Index = index,
				Url = t.Get("Url").ToPrintString(),
				Referer = t.Get("Referer").IsNil() ? pageUrl : t.Get("Referer").ToPrintString(),
				FileExtensionHint = t.Get("FileExtensionHint").IsNil() ? null : t.Get("FileExtensionHint").ToPrintString()
			};
			foreach (TablePair p in t.Get("Headers").Table.Pairs)
			{
				r.Headers[p.Key.ToPrintString()] = p.Value.ToPrintString();
			}
			r.BackupUrls.AddRange(t.Get("BackupUrls").Table.Values.Select(v => v.ToPrintString()));
			return r;
		}

		internal static string DefaultSetting(string name)
		{
			switch (name)
			{
				case "Downloads.MaxScrapingDepth":
					return "1";
				default:
					return null;
			}
		}

		private static bool IsTrue(string s)
		{
			return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
		}

		private static string FirstLine(string s)
		{
			int i = s.IndexOfAny(new[] { '\r', '\n' });
			return i < 0 ? s : s.Substring(0, i);
		}
	}
}
