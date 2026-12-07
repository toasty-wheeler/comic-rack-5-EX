using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace cYo.Projects.ComicRack.Downloader
{
	// Comic sites read by Girbons' comics-downloader (see ComicsDownloaderTool)
	public partial class GalleryDownloader
	{
		private static bool ComicsDownloaderCanTry(string url) => ComicsDownloaderTool.Supports(url) && ComicsDownloaderTool.IsAvailable;

		private bool TryComicsDownloader()
		{
			if (!ComicsDownloaderCanTry(job.Url))
			{
				return false;
			}
			job.Site = "comics-downloader";
			job.StatusText = "Downloading with comics-downloader";
			job.WriteLog($"Using comics-downloader for {UrlUtility.Host(job.Url)}");
			string staging = Path.Combine(Path.GetTempPath(), "ComicRack-Downloads", job.Id.ToString("N") + "-cd");
			string outputRoot = string.IsNullOrWhiteSpace(job.Options.OutputFolder) ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : job.Options.OutputFolder;
			try
			{
				MangaDownloaderTool.RunResult r = ComicsDownloaderTool.Download(job.Url, staging, job.Options.Format, line =>
				{
					if (string.IsNullOrWhiteSpace(line))
					{
						return;
					}
					ComicsDownloaderTool.LogEntry entry = ComicsDownloaderTool.ParseLine(line);
					if (entry == null)
					{
						// Progress bars and other terminal output
						return;
					}
					job.WriteLog(entry.Level + ": " + entry.Message);
					if (entry.Level == "info" && !entry.Message.Contains("new comics-downloader version"))
					{
						job.StatusText = entry.Message.TrimEnd('.');
					}
				}, saved =>
				{
					// staging/comics/<site>/<name>/<name>-<issue>.cbz -> <output>/<name>/<name>-<issue>.cbz
					string series = ComicPackager.SafeFileName(Path.GetFileName(Path.GetDirectoryName(saved)) ?? "comics-downloader");
					string folder = Path.Combine(outputRoot, series);
					Directory.CreateDirectory(folder);
					string target = Path.Combine(folder, Path.GetFileName(saved));
					for (int i = 2; File.Exists(target); i++)
					{
						target = Path.Combine(folder, Path.GetFileNameWithoutExtension(saved) + $" ({i})" + Path.GetExtension(saved));
					}
					File.Move(saved, target);
					job.WriteLog("Saved " + target);
					job.AddOutput(target);
					if (job.Title == job.Url)
					{
						job.Title = series;
					}
					job.StatusText = $"Saved {job.OutputFiles.Length} file(s)";
				}, cancel);
				List<string> errors = ComicsDownloaderTool.Errors(r);
				if (job.OutputFiles.Length == 0)
				{
					if (errors.Any(e => e.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0))
					{
						job.WriteLog("comics-downloader doesn't support this page");
						return false;
					}
					string details = (r.Output + r.Errors).Trim();
					if (details.IndexOf("Site currently disabled", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						throw new ModuleException("comics-downloader has switched off its support for this site") { Details = details };
					}
					throw new ModuleException("comics-downloader: " + (errors.LastOrDefault() ?? "no files were saved")) { Details = details };
				}
				if (errors.Count > 0)
				{
					job.WriteLog($"comics-downloader reported {errors.Count} error(s); {job.OutputFiles.Length} file(s) were saved");
				}
				if (job.Options.Format != OutputFormat.Cbz && job.Options.Format != OutputFormat.Pdf)
				{
					job.WriteLog("comics-downloader writes CBZ or PDF only; the files were saved as CBZ");
				}
				return true;
			}
			catch (MangaDownloaderTool.ToolException e)
			{
				throw new ModuleException(e.Message) { Details = e.Details };
			}
			finally
			{
				try
				{
					if (Directory.Exists(staging))
					{
						Directory.Delete(staging, recursive: true);
					}
				}
				catch (Exception)
				{
				}
			}
		}
	}
}
