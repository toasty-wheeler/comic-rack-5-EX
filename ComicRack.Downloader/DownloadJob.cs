using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace cYo.Projects.ComicRack.Downloader
{
	public enum DownloadStatus
	{
		Queued,
		Running,
		Completed,
		Failed,
		Canceled
	}

	public enum OutputFormat
	{
		Cbz,
		Cb7,
		Cbt,
		Pdf,
		Folder
	}

	public class DownloadOptions
	{
		public string OutputFolder { get; set; }

		public OutputFormat Format { get; set; } = OutputFormat.Cbz;

		public int ParallelImages { get; set; } = 4;

		public int Retries { get; set; } = 3;

		// Keep going when single images fail instead of failing the whole gallery
		public bool SkipFailedPages { get; set; }

		// Re-encode JPEG and PNG pages as WebP at this quality (1-100), 0 keeps the pages as downloaded
		public int WebPQuality { get; set; }

		// The web comic (.cbw) the pages go into instead of a book of their own; set for episodes
		// of a webcomic, however they are downloaded
		public string WebComicArchive { get; set; }

		// Downloaded page file (path without extension) -> the image URL it came from, so the web
		// comic archive knows which pages it already has
		[Newtonsoft.Json.JsonIgnore]
		public System.Collections.Concurrent.ConcurrentDictionary<string, string> PageSources { get; private set; } = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		public DownloadOptions Clone()
		{
			DownloadOptions clone = (DownloadOptions)MemberwiseClone();
			clone.PageSources = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			return clone;
		}

		internal static string SourceKey(string file)
		{
			return Path.Combine(Path.GetDirectoryName(file) ?? string.Empty, Path.GetFileNameWithoutExtension(file));
		}

		internal void RecordSource(string file, string url)
		{
			if (!string.IsNullOrEmpty(url) && !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
			{
				PageSources[SourceKey(file)] = url;
			}
		}
	}

	public class DownloadJob
	{
		private readonly object sync = new object();

		private readonly StringBuilder log = new StringBuilder();

		private readonly List<string> outputFiles = new List<string>();

		private DownloadStatus status;

		private string statusText = "Queued";

		private string title;

		private float progress;

		// Ends the error of downloads that only work through the user's browser (Cloudflare checks)
		public const string BrowserHint = "Open the page in your browser and send it with the ComicRack browser extension instead.";

		public bool NeedsBrowser => status == DownloadStatus.Failed && Error != null && Error.Contains(BrowserHint);

		public Guid Id { get; } = Guid.NewGuid();

		public string Url { get; }

		public DownloadOptions Options { get; }

		public string Site { get; internal set; }

		public string Error { get; internal set; }

		public DateTime Added { get; } = DateTime.Now;

		// Download even if the same gallery or chapter was downloaded before
		public bool Force { get; internal set; }

		// A series page: downloading it again fetches only chapters that aren't there yet
		public bool IsSeries { get; internal set; }

		// Nothing was downloaded because everything was already there
		public bool IsSkipped { get; internal set; }

		// Its pages come from the browser extension, not a worker
		public bool IsExternal { get; internal set; }

		internal CancellationTokenSource Cancellation { get; private set; } = new CancellationTokenSource();

		public DownloadJob(string url, DownloadOptions options)
		{
			Url = url.Trim();
			Options = options;
			title = Url;
		}

		// A download from the list saved by the last run. One that was running carries on; one
		// the browser was sending can't, so it is shown as canceled.
		internal DownloadJob(Saved s)
		{
			Id = s.Id == Guid.Empty ? Guid.NewGuid() : s.Id;
			Url = s.Url.Trim();
			Options = s.Options ?? new DownloadOptions();
			title = string.IsNullOrWhiteSpace(s.Title) ? Url : s.Title;
			Added = s.Added == default ? DateTime.Now : s.Added;
			Site = s.Site;
			Error = s.Error;
			Force = s.Force;
			IsSeries = s.IsSeries;
			IsSkipped = s.IsSkipped;
			IsExternal = s.IsExternal;
			outputFiles.AddRange((s.OutputFiles ?? new string[0]).Where(f => !string.IsNullOrEmpty(f)));
			log.Append(s.Log ?? string.Empty);
			status = s.Status;
			statusText = s.StatusText ?? s.Status.ToString();
			progress = s.Progress;
			if (status == DownloadStatus.Running || (status == DownloadStatus.Queued && IsExternal))
			{
				if (IsExternal)
				{
					status = DownloadStatus.Canceled;
					statusText = "Canceled (ComicRack was closed)";
				}
				else
				{
					status = DownloadStatus.Queued;
					statusText = "Queued";
					progress = 0f;
					outputFiles.Clear();
				}
			}
		}

		internal Saved ToSaved(int maxLog)
		{
			string text = Log;
			if (text.Length > maxLog)
			{
				text = "…" + text.Substring(text.Length - maxLog);
			}
			return new Saved
			{
				Id = Id,
				Url = Url,
				Title = Title,
				Site = Site,
				Error = Error,
				Added = Added,
				Force = Force,
				IsSeries = IsSeries,
				IsSkipped = IsSkipped,
				IsExternal = IsExternal,
				Status = Status,
				StatusText = StatusText,
				Progress = Progress,
				OutputFiles = OutputFiles,
				Log = text,
				Options = Options
			};
		}

		// A download as kept in the list file
		public class Saved
		{
			public Guid Id { get; set; }

			public string Url { get; set; }

			public string Title { get; set; }

			public string Site { get; set; }

			public string Error { get; set; }

			public DateTime Added { get; set; }

			public bool Force { get; set; }

			public bool IsSeries { get; set; }

			public bool IsSkipped { get; set; }

			public bool IsExternal { get; set; }

			public DownloadStatus Status { get; set; }

			public string StatusText { get; set; }

			public float Progress { get; set; }

			public string[] OutputFiles { get; set; }

			public string Log { get; set; }

			public DownloadOptions Options { get; set; }
		}

		public event EventHandler Changed;

		public string Title
		{
			get => title;
			internal set
			{
				title = string.IsNullOrWhiteSpace(value) ? Url : value;
				OnChanged();
			}
		}

		public DownloadStatus Status
		{
			get => status;
			internal set
			{
				status = value;
				OnChanged();
			}
		}

		public string StatusText
		{
			get => statusText;
			internal set
			{
				statusText = value;
				OnChanged();
			}
		}

		// 0..1
		public float Progress
		{
			get => progress;
			internal set
			{
				progress = Math.Max(0f, Math.Min(1f, value));
				OnChanged();
			}
		}

		public bool IsFinished => status == DownloadStatus.Completed || status == DownloadStatus.Failed || status == DownloadStatus.Canceled;

		public string[] OutputFiles
		{
			get
			{
				lock (sync)
				{
					return outputFiles.ToArray();
				}
			}
		}

		public string Log
		{
			get
			{
				lock (sync)
				{
					return log.ToString();
				}
			}
		}

		internal void AddOutput(string file)
		{
			if (!string.IsNullOrEmpty(Options.WebComicArchive) && !string.Equals(Path.GetFullPath(file), Path.GetFullPath(Options.WebComicArchive), StringComparison.OrdinalIgnoreCase))
			{
				// A book made by another downloader (manga-downloader, comics-downloader…): its
				// pages go into the web comic too
				file = WebComicArchiver.MoveIntoArchive(file, this);
			}
			lock (sync)
			{
				if (outputFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
				{
					return;
				}
				outputFiles.Add(file);
			}
			OnChanged();
		}

		internal void WriteLog(string message)
		{
			lock (sync)
			{
				log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {message}");
			}
		}

		public void Cancel()
		{
			Cancellation.Cancel();
		}

		// Prepares a finished job to run again
		internal void Reset()
		{
			Cancellation = new CancellationTokenSource();
			Error = null;
			lock (sync)
			{
				outputFiles.Clear();
			}
			progress = 0f;
			IsSkipped = false;
			statusText = "Queued";
			Status = DownloadStatus.Queued;
		}

		private void OnChanged()
		{
			Changed?.Invoke(this, EventArgs.Empty);
		}
	}
}
