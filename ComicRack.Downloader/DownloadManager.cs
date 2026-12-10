using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace cYo.Projects.ComicRack.Downloader
{
	// Queue of gallery downloads processed by a few background workers
	public partial class DownloadManager : IDisposable
	{
		private readonly object sync = new object();

		private readonly List<DownloadJob> jobs = new List<DownloadJob>();

		private readonly AutoResetEvent workAvailable = new AutoResetEvent(false);

		private readonly List<Thread> workers = new List<Thread>();

		private volatile bool disposed;

		private ModuleCatalog catalog;

		private readonly Func<ModuleCatalog> catalogFactory;

		public int MaxConcurrentJobs { get; }

		public Func<string, string> GetSetting { get; set; }

		public Func<DownloadJob, GalleryInfo, IList<ChapterEntry>, IList<ChapterEntry>> SelectChapters { get; set; }

		// Downloads made earlier; null keeps only the check against the current list
		public DownloadHistory History { get; set; }

		public event EventHandler<DownloadJob> JobAdded;

		public event EventHandler<DownloadJob> JobChanged;

		public event EventHandler<DownloadJob> JobRemoved;

		public event EventHandler<DownloadJob> JobCompleted;

		// The web comic (.cbw) a link's pages belong in, or null when the link isn't a webcomic's
		public Func<string, string> ArchiveFor { get; set; }

		private DownloadOptions WithArchive(string url, DownloadOptions options)
		{
			DownloadOptions o = options.Clone();
			if (string.IsNullOrEmpty(o.WebComicArchive))
			{
				try
				{
					o.WebComicArchive = ArchiveFor?.Invoke(url);
				}
				catch (Exception)
				{
				}
			}
			return o;
		}

		public DownloadManager(Func<ModuleCatalog> catalogFactory, int maxConcurrentJobs = 2)
		{
			this.catalogFactory = catalogFactory;
			MaxConcurrentJobs = Math.Max(1, maxConcurrentJobs);
		}

		public ModuleCatalog Catalog
		{
			get
			{
				lock (sync)
				{
					return catalog ?? (catalog = catalogFactory());
				}
			}
		}

		// Re-reads the module folders (e.g. after updating the modules)
		public void ReloadCatalog()
		{
			lock (sync)
			{
				catalog = null;
			}
		}

		public IReadOnlyList<DownloadJob> Jobs
		{
			get
			{
				lock (sync)
				{
					return jobs.ToList();
				}
			}
		}

		// Why the page shouldn't be downloaded again: it is in the list or was downloaded before; null if it is new
		public string CheckDuplicate(string url)
		{
			string key = DownloadHistory.Normalize(url);
			if (key == null)
			{
				return null;
			}
			DownloadJob same = Jobs.FirstOrDefault(j => !j.IsSkipped && !(j.IsSeries && j.IsFinished) && DownloadHistory.Normalize(j.Url) == key
				&& (j.Status == DownloadStatus.Queued || j.Status == DownloadStatus.Running || (j.Status == DownloadStatus.Completed && j.OutputFiles.Length > 0)));
			if (same != null)
			{
				return same.Status == DownloadStatus.Completed
					? $"\"{same.Title}\" was already downloaded:\n{same.OutputFiles[0]}"
					: $"\"{same.Title}\" is already in the download list.";
			}
			return History?.Find(url)?.Describe();
		}

		// Throws DuplicateDownloadException for a page that is already queued or downloaded, unless force is set
		public DownloadJob Add(string url, DownloadOptions options, bool force = false)
		{
			if (!force)
			{
				string duplicate = CheckDuplicate(url);
				if (duplicate != null)
				{
					throw new DuplicateDownloadException(duplicate);
				}
			}
			DownloadJob job = new DownloadJob(url, WithArchive(url, options)) { Force = force };
			job.Changed += Job_Changed;
			lock (sync)
			{
				jobs.Add(job);
				EnsureWorkers();
			}
			JobAdded?.Invoke(this, job);
			ScheduleSave();
			workAvailable.Set();
			return job;
		}

		// A job whose pages are supplied from outside (the browser extension) instead of a worker;
		// it is listed like any other job but never picked up by the workers while running
		public DownloadJob AddExternal(string url, DownloadOptions options, bool force = false)
		{
			DownloadJob job = new DownloadJob(url, WithArchive(url, options)) { Force = force, IsExternal = true };
			job.Changed += Job_Changed;
			job.Status = DownloadStatus.Running;
			lock (sync)
			{
				jobs.Add(job);
			}
			JobAdded?.Invoke(this, job);
			ScheduleSave();
			return job;
		}

		// Hands an external job to the workers (e.g. a series page the browser can't download in one go)
		public void QueueExternal(DownloadJob job)
		{
			job.Reset();
			lock (sync)
			{
				EnsureWorkers();
			}
			workAvailable.Set();
		}

		public void CompleteExternal(DownloadJob job)
		{
			RecordHistory(job);
			ScheduleSave();
			JobCompleted?.Invoke(this, job);
		}

		public void Retry(DownloadJob job)
		{
			if (job.IsFinished)
			{
				// Asking for it again means the user wants it again
				job.Force = true;
				job.Reset();
				workAvailable.Set();
			}
		}

		public void Remove(DownloadJob job)
		{
			job.Cancel();
			lock (sync)
			{
				jobs.Remove(job);
			}
			job.Changed -= Job_Changed;
			JobRemoved?.Invoke(this, job);
			ScheduleSave();
		}

		public void ClearFinished()
		{
			foreach (DownloadJob job in Jobs.Where(j => j.Status == DownloadStatus.Completed))
			{
				Remove(job);
			}
		}

		private void Job_Changed(object sender, EventArgs e)
		{
			JobChanged?.Invoke(this, (DownloadJob)sender);
			ScheduleSave();
		}

		private void EnsureWorkers()
		{
			while (workers.Count < MaxConcurrentJobs)
			{
				// Larger stack: MoonSharp and deeply nested HTML both recurse
				Thread t = new Thread(WorkerLoop, 16 * 1024 * 1024)
				{
					IsBackground = true,
					Name = "Downloader " + (workers.Count + 1),
					Priority = ThreadPriority.BelowNormal
				};
				workers.Add(t);
				t.Start();
			}
		}

		private DownloadJob TakeNext()
		{
			lock (sync)
			{
				DownloadJob job = jobs.FirstOrDefault(j => j.Status == DownloadStatus.Queued);
				if (job != null)
				{
					job.Status = DownloadStatus.Running;
				}
				return job;
			}
		}

		private void WorkerLoop()
		{
			while (!disposed)
			{
				DownloadJob job = TakeNext();
				if (job == null)
				{
					workAvailable.WaitOne(1000);
					continue;
				}
				GalleryDownloader downloader = new GalleryDownloader(Catalog, job)
				{
					Enqueue = url =>
					{
						try
						{
							Add(url, job.Options);
							return true;
						}
						catch (DuplicateDownloadException)
						{
							return false;
						}
					},
					History = History,
					GetSetting = GetSetting,
					SelectChapters = SelectChapters
				};
				downloader.Run();
				RecordHistory(job);
				ScheduleSave();
				JobCompleted?.Invoke(this, job);
				// Wake another worker in case several jobs are waiting
				workAvailable.Set();
			}
		}

		public void Dispose()
		{
			SaveNow();
			disposed = true;
			foreach (DownloadJob job in Jobs)
			{
				job.Cancel();
			}
			workAvailable.Set();
		}
	}
}
