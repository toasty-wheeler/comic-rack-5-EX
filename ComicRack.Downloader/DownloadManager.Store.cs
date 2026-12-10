using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;
using Newtonsoft.Json;

namespace cYo.Projects.ComicRack.Downloader
{
	// The download list is kept between runs, the way HDoujin Downloader keeps it (see
	// DownloaderStore): finished downloads stay listed with their files and log, and queued ones
	// carry on at the next start
	public partial class DownloadManager
	{
		// Characters of each download's log that are kept
		private const int MaxSavedLog = 20000;

		private readonly object storeLock = new object();

		private DownloaderStore store;

		private Timer saveTimer;

		private int savePending;

		public DownloaderStore Store => store;

		// Reads the list saved by the last run (or the Downloads.json of an earlier version) and
		// keeps it saved from now on
		public void UseStore(DownloaderStore downloaderStore, string oldJsonFile = null)
		{
			store = downloaderStore;
			store.StartupBackup();
			List<DownloadJob.Saved> saved = new List<DownloadJob.Saved>();
			try
			{
				saved = store.LoadList();
			}
			catch (Exception)
			{
				// A damaged list only loses the old list (backup.manga still has it)
			}
			bool migrated = false;
			if (oldJsonFile != null && File.Exists(oldJsonFile))
			{
				try
				{
					saved.AddRange(JsonConvert.DeserializeObject<List<DownloadJob.Saved>>(File.ReadAllText(oldJsonFile)) ?? new List<DownloadJob.Saved>());
					File.Move(oldJsonFile, oldJsonFile + ".imported");
					migrated = true;
				}
				catch (Exception)
				{
				}
			}
			AddSaved(saved);
			if (migrated)
			{
				SaveNow();
			}
		}

		// Adds downloads from a saved list; returns how many were added
		private int AddSaved(IEnumerable<DownloadJob.Saved> saved)
		{
			int added = 0;
			bool queued = false;
			foreach (DownloadJob.Saved s in saved)
			{
				if (string.IsNullOrWhiteSpace(s?.Url))
				{
					continue;
				}
				DownloadJob job = new DownloadJob(s);
				job.Changed += Job_Changed;
				lock (sync)
				{
					jobs.Add(job);
				}
				JobAdded?.Invoke(this, job);
				added++;
				queued |= job.Status == DownloadStatus.Queued;
			}
			if (queued)
			{
				lock (sync)
				{
					EnsureWorkers();
				}
				workAvailable.Set();
			}
			return added;
		}

		public class ImportSummary
		{
			public int Downloads;

			public int AlreadyListed;

			public int History;

			public int HistoryWithoutFile;
		}

		// HDoujin Downloader's list and history (its folder, which isn't changed). Downloads already
		// in the list aren't added again; downloads it hadn't finished are added stopped, not started.
		public ImportSummary ImportHDoujin(string folder)
		{
			DownloaderStore.ImportResult r = DownloaderStore.ReadHDoujin(folder);
			ImportSummary summary = new ImportSummary { HistoryWithoutFile = r.HistoryWithoutFile };
			HashSet<string> listed = new HashSet<string>(Jobs.Select(j => DownloadHistory.Normalize(j.Url) ?? j.Url), StringComparer.OrdinalIgnoreCase);
			List<DownloadJob.Saved> add = new List<DownloadJob.Saved>();
			foreach (DownloadJob.Saved s in r.Jobs.OrderBy(j => j.Added))
			{
				if (!listed.Add(DownloadHistory.Normalize(s.Url) ?? s.Url))
				{
					summary.AlreadyListed++;
					continue;
				}
				if (s.Status == DownloadStatus.Queued)
				{
					s.Status = DownloadStatus.Canceled;
					s.StatusText = "Stopped (imported)";
				}
				s.Log = $"[{DateTime.Now:HH:mm:ss}] Imported from HDoujin Downloader";
				add.Add(s);
			}
			summary.Downloads = AddSaved(add);
			if (History != null)
			{
				summary.History = History.AddMany(r.History.Where(h => h.Item2 != null)
					.Select(h => new DownloadedItem { Url = h.Item1, Path = h.Item2, Title = h.Item3, Date = h.Item4 }));
			}
			SaveNow();
			return summary;
		}

		// At most every two seconds while downloads change
		private void ScheduleSave()
		{
			if (store == null || Interlocked.Exchange(ref savePending, 1) != 0)
			{
				return;
			}
			if (saveTimer == null)
			{
				Interlocked.CompareExchange(ref saveTimer, new Timer(_ => SaveNow()), null);
			}
			saveTimer.Change(2000, Timeout.Infinite);
		}

		// Writes the list now (also called when ComicRack closes)
		public void SaveNow()
		{
			if (store == null)
			{
				return;
			}
			Interlocked.Exchange(ref savePending, 0);
			lock (storeLock)
			{
				try
				{
					store.SaveList(Jobs.Select(j => j.ToSaved(MaxSavedLog)));
				}
				catch (Exception)
				{
					// Tried again at the next change
				}
			}
		}

		// Every finished download is remembered, whichever downloader made it, so it isn't
		// downloaded twice. Series pages and whole webcomic archives aren't: downloading them
		// again fetches what is new.
		private void RecordHistory(DownloadJob job)
		{
			if (History == null || job.Status != DownloadStatus.Completed || job.IsSeries || job.IsSkipped)
			{
				return;
			}
			string[] files = job.OutputFiles;
			if (files.Length == 0 || (DosageLinks.TryParse(job.Url, out _, out _, out bool archive) && archive))
			{
				return;
			}
			try
			{
				DownloadedItem known = History.Find(job.Url);
				if (known == null || known.InLibrary)
				{
					History.Add(job.Url, files[0], job.Title);
				}
			}
			catch (Exception)
			{
			}
		}
	}
}
