using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using cYo.Common.Windows.Forms.Theme;
using cYo.Projects.ComicRack.Downloader;
using cYo.Projects.ComicRack.Downloader.Webcomics;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;

namespace cYo.Projects.ComicRack.Viewer.Views
{
	// Webcomics half of the Downloads tab: a list of followed webcomics (RSS/Atom feeds, or the chapter list of a
	// download module) that are checked in the background; new episodes show a notification.
	public class WebcomicsView : SubView
	{
		#region Monitor (runs without the tab)

		private static readonly object monitorLock = new object();

		private static WebcomicMonitor monitor;

		private static readonly List<NewEntriesEventArgs> pendingNotifications = new List<NewEntriesEventArgs>();

		private static System.Threading.Timer notificationTimer;

		public static string StoreFile => Path.Combine(Program.Paths.ApplicationDataPath, "Webcomics.json");

		public static WebcomicMonitor Monitor
		{
			get
			{
				lock (monitorLock)
				{
					if (monitor == null)
					{
						monitor = new WebcomicMonitor(StoreFile, () => DownloaderView.Manager.Catalog)
						{
							IntervalMinutes = Program.Settings.WebcomicCheckMinutes
						};
						monitor.NewEntries += Monitor_NewEntries;
						monitor.Changed += (s, e) => UnseenChanged?.Invoke(null, EventArgs.Empty);
						WebComicArchives.Attach(monitor);
					}
					// The download folder may have been changed in the settings
					monitor.ArchiveFolder = WebComicArchives.Folder;
					return monitor;
				}
			}
		}

		public static int UnseenCount => Monitor.UnseenCount;

		// Opens each comic's web comic file (.cbw): its saved pages, plus the site's when it can be read
		private void OpenArchives(List<Webcomic> comics)
		{
			foreach (Webcomic c in comics.Take(5))
			{
				string file;
				try
				{
					file = Monitor.EnsureArchive(c, network: false);
				}
				catch (Exception e)
				{
					MessageBox.Show(this, "The web comic file couldn't be made: " + e.Message, "Webcomics", MessageBoxButtons.OK, MessageBoxIcon.Error);
					return;
				}
				Program.MainForm?.OpenBooks?.Open(file, inNewSlot: true);
			}
		}

		// Raised (on any thread) when the number of new episodes may have changed
		public static event EventHandler UnseenChanged;

		public static void StartMonitor()
		{
			Monitor.Start();
		}

		private static void Monitor_NewEntries(object sender, NewEntriesEventArgs e)
		{
			if (e.Webcomic.AutoDownload)
			{
				try
				{
					DownloadOptions options = DownloaderView.OptionsFromSettings();
					// Oldest first, so the episodes arrive in reading order
					foreach (WebcomicEntry entry in e.Entries.Reverse())
					{
						if (!string.IsNullOrEmpty(entry.Link) && CanDownloadLink(entry.Link))
						{
							try
							{
								DownloaderView.Manager.Add(entry.Link, options);
							}
							catch (DuplicateDownloadException)
							{
								// Downloaded before or already queued
							}
						}
					}
				}
				catch (Exception)
				{
				}
			}
			if (!Program.Settings.WebcomicNotify)
			{
				return;
			}
			// A check goes through all webcomics one after another: one notification for all of them
			lock (pendingNotifications)
			{
				pendingNotifications.Add(e);
				if (notificationTimer == null)
				{
					notificationTimer = new System.Threading.Timer(_ => ShowPendingNotification());
				}
				notificationTimer.Change(3000, Timeout.Infinite);
			}
		}

		private static void ShowPendingNotification()
		{
			List<NewEntriesEventArgs> list;
			lock (pendingNotifications)
			{
				list = pendingNotifications.ToList();
				pendingNotifications.Clear();
			}
			if (list.Count == 0)
			{
				return;
			}
			string title;
			string text;
			List<(Webcomic Webcomic, List<WebcomicEntry> Entries)> byComic = list
				.GroupBy(e => e.Webcomic)
				.Select(g => (g.Key, g.SelectMany(e => e.Entries).ToList()))
				.ToList();
			if (byComic.Count == 1)
			{
				List<WebcomicEntry> entries = byComic[0].Entries;
				title = entries.Count == 1 ? $"New in {byComic[0].Webcomic.Title}" : $"{entries.Count} new in {byComic[0].Webcomic.Title}";
				text = string.Join(Environment.NewLine, entries.Take(3).Select(x => x.Title));
				if (entries.Count > 3)
				{
					text += Environment.NewLine + $"and {entries.Count - 3} more";
				}
			}
			else
			{
				int count = byComic.Sum(c => c.Entries.Count);
				title = $"{count} new episodes";
				text = string.Join(Environment.NewLine, byComic.Take(4).Select(c => c.Entries.Count == 1 ? $"{c.Webcomic.Title}: {c.Entries[0].Title}" : $"{c.Webcomic.Title}: {c.Entries.Count} new"));
				if (byComic.Count > 4)
				{
					text += Environment.NewLine + $"and {byComic.Count - 4} more webcomics";
				}
			}
			if (byComic.All(c => c.Webcomic.AutoDownload))
			{
				text += Environment.NewLine + "Downloading…";
			}
			MainForm mainForm = Program.MainForm;
			if (mainForm != null && !mainForm.IsDisposed)
			{
				// Balloon text is limited to 255 characters
				mainForm.ShowTrayNotification(title, text.Length > 250 ? text.Substring(0, 250) + "…" : text, mainForm.ShowWebcomics);
			}
		}

		#endregion

		private readonly TextBox txtUrl = new TextBox();

		private readonly Button btAdd = new Button();

		private readonly Button btCheck = new Button();

		private readonly Button btList = new Button();

		private readonly Button btWebComic = new Button();

		private readonly Button btBrowseWebComics = new Button();

		private readonly NumericUpDown numInterval = new NumericUpDown();

		private readonly CheckBox chkNotify = new CheckBox();

		private readonly Label lblStatus = new Label();

		private readonly ListView lvComics = new ListView();

		private readonly ListView lvEpisodes = new ListView();

		private readonly ContextMenuStrip comicMenu = new ContextMenuStrip();

		private readonly ContextMenuStrip episodeMenu = new ContextMenuStrip();

		private ToolStripMenuItem miAutoDownload;

		private ToolStripMenuItem miDownloadNew;

		private ToolStripMenuItem miDownloadEpisode;

		private ToolStripMenuItem miDownloadArchive;

		private Font boldFont;

		private bool initialized;

		private bool adding;

		private bool refreshQueued;

		public WebcomicsView()
		{
			// No caption bar: it sits under the Webcomics section header of the Downloads tab
		}

		private void BuildLayout()
		{
			SuspendLayout();
			Padding = new Padding(8);
			boldFont = new Font(Font, FontStyle.Bold);

			TableLayoutPanel top = new TableLayoutPanel
			{
				Dock = DockStyle.Top,
				AutoSize = true,
				ColumnCount = 7,
				RowCount = 2,
				Padding = new Padding(0, 0, 0, 6)
			};
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

			top.Controls.Add(MakeLabel("Webcomic or RSS feed:"), 0, 0);
			txtUrl.Dock = DockStyle.Fill;
			txtUrl.Margin = new Padding(3, 4, 3, 3);
			txtUrl.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Enter)
				{
					e.SuppressKeyPress = true;
					AddWebcomic();
				}
			};
			top.Controls.Add(txtUrl, 1, 0);
			btAdd.Text = "Follow";
			btAdd.AutoSize = true;
			btAdd.Click += (s, e) => AddWebcomic();
			top.Controls.Add(btAdd, 2, 0);
			btCheck.Text = "Check Now";
			btCheck.AutoSize = true;
			btCheck.Click += (s, e) => CheckNow(null);
			top.Controls.Add(btCheck, 3, 0);
			btList.Text = "Comic List…";
			btList.AutoSize = true;
			btList.Click += (s, e) => ShowComicList();
			top.Controls.Add(btList, 4, 0);
			// A web comic file (.cbw) for a page: read from the site page by page
			btWebComic.Text = "Add Web Comic…";
			btWebComic.AutoSize = true;
			btWebComic.Click += (s, e) =>
			{
				string url = txtUrl.Text.Trim();
				Dialogs.WebComicDialog.Show(FindForm(), Uri.TryCreate(url, UriKind.Absolute, out _) ? url : null);
			};
			top.Controls.Add(btWebComic, 5, 0);
			// About 1,800 web comics ready to add, from dosage's list
			btBrowseWebComics.Text = "Browse Web Comics…";
			btBrowseWebComics.AutoSize = true;
			btBrowseWebComics.Click += (s, e) => Dialogs.WebComicBrowserDialog.Show(FindForm());
			top.Controls.Add(btBrowseWebComics, 6, 0);

			FlowLayoutPanel options = new FlowLayoutPanel
			{
				Dock = DockStyle.Fill,
				AutoSize = true,
				WrapContents = true,
				Margin = new Padding(0)
			};
			Label lblEvery = MakeLabel("Check every");
			lblEvery.Margin = new Padding(3, 6, 3, 3);
			options.Controls.Add(lblEvery);
			numInterval.Minimum = 10;
			numInterval.Maximum = 24 * 60;
			numInterval.Increment = 10;
			numInterval.Width = 60;
			numInterval.Margin = new Padding(3, 3, 3, 3);
			options.Controls.Add(numInterval);
			Label lblMinutes = MakeLabel("minutes");
			lblMinutes.Margin = new Padding(0, 6, 16, 3);
			options.Controls.Add(lblMinutes);
			chkNotify.Text = "Show a notification for new episodes";
			chkNotify.AutoSize = true;
			chkNotify.Margin = new Padding(3, 5, 16, 3);
			options.Controls.Add(chkNotify);
			lblStatus.AutoSize = true;
			lblStatus.Margin = new Padding(3, 6, 3, 3);
			lblStatus.ForeColor = SystemColors.GrayText;
			options.Controls.Add(lblStatus);
			top.Controls.Add(options, 0, 1);
			top.SetColumnSpan(options, 7);

			SetupList(lvComics);
			lvComics.Columns.Add("Webcomic", 260);
			lvComics.Columns.Add("New", 50, HorizontalAlignment.Right);
			lvComics.Columns.Add("Latest episode", 280);
			lvComics.Columns.Add("Released", 110);
			lvComics.Columns.Add("Checked", 110);
			lvComics.Columns.Add("Source", 200);
			lvComics.LabelEdit = true;
			lvComics.MultiSelect = true;
			lvComics.AfterLabelEdit += ComicRenamed;
			lvComics.SelectedIndexChanged += (s, e) => FillEpisodes();
			lvComics.DoubleClick += (s, e) => OpenLinks(SelectedComics().Select(c => c.PageUrl));
			lvComics.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Delete)
				{
					RemoveSelected();
				}
				else if (e.KeyCode == Keys.F2 && lvComics.SelectedItems.Count == 1)
				{
					lvComics.SelectedItems[0].BeginEdit();
				}
			};
			lvComics.ContextMenuStrip = comicMenu;

			comicMenu.Items.Add("Open Web Comic", null, (s, e) => OpenArchives(SelectedComics()));
			comicMenu.Items.Add("Open Webcomic Page", null, (s, e) => OpenLinks(SelectedComics().Select(c => c.PageUrl)));
			comicMenu.Items.Add("Open Newest Episode", null, (s, e) =>
			{
				List<WebcomicEntry> latest = SelectedComics().Select(c => Read(() => c.Latest)).Where(x => x != null).ToList();
				OpenEntries(latest);
			});
			miDownloadNew = new ToolStripMenuItem("Download New Episodes", null, (s, e) => DownloadEntries(SelectedComics().SelectMany(c => Read(() => c.Entries.Where(x => !x.Seen).Reverse().ToList()))));
			comicMenu.Items.Add(miDownloadNew);
			miDownloadArchive = new ToolStripMenuItem("Download Whole Archive", null, (s, e) => DownloadArchives(SelectedComics().Select(c => DosageCatalog.Find(c.DosageName)).Where(d => d != null)));
			comicMenu.Items.Add(miDownloadArchive);
			comicMenu.Items.Add("Mark All as Read", null, (s, e) => SelectedComics().ForEach(c => Monitor.MarkSeen(c)));
			comicMenu.Items.Add("Check Now", null, (s, e) => CheckNow(SelectedComics()));
			comicMenu.Items.Add(new ToolStripSeparator());
			miAutoDownload = new ToolStripMenuItem("Download New Episodes Automatically", null, (s, e) =>
			{
				bool on = !miAutoDownload.Checked;
				List<Webcomic> list = SelectedComics();
				Monitor.Update(() => list.ForEach(c => c.AutoDownload = on));
			});
			comicMenu.Items.Add(miAutoDownload);
			comicMenu.Items.Add("Rename", null, (s, e) =>
			{
				if (lvComics.SelectedItems.Count == 1)
				{
					lvComics.SelectedItems[0].BeginEdit();
				}
			});
			comicMenu.Items.Add("Copy Link", null, (s, e) => CopyLinks(SelectedComics().Select(c => c.PageUrl)));
			comicMenu.Items.Add("Copy Feed Link", null, (s, e) => CopyLinks(SelectedComics().Select(c => c.FeedUrl)));
			comicMenu.Items.Add(new ToolStripSeparator());
			comicMenu.Items.Add("Unfollow", null, (s, e) => RemoveSelected());
			comicMenu.Opening += (s, e) =>
			{
				List<Webcomic> list = SelectedComics();
				e.Cancel = list.Count == 0;
				miAutoDownload.Checked = list.Count > 0 && list.All(c => c.AutoDownload);
				miAutoDownload.Enabled = list.Any(CanDownload);
				miDownloadNew.Enabled = list.Any(c => CanDownload(c) && Read(() => c.UnseenCount) > 0);
				miDownloadArchive.Visible = list.Any(c => c.Source == WebcomicSource.Dosage);
			};

			SetupList(lvEpisodes);
			lvEpisodes.Columns.Add("Episode", 520);
			lvEpisodes.Columns.Add("Released", 200);
			lvEpisodes.MultiSelect = true;
			lvEpisodes.DoubleClick += (s, e) => OpenEntries(SelectedEpisodes());
			lvEpisodes.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Enter)
				{
					OpenEntries(SelectedEpisodes());
				}
			};
			lvEpisodes.ContextMenuStrip = episodeMenu;
			episodeMenu.Items.Add("Open in Browser", null, (s, e) => OpenEntries(SelectedEpisodes()));
			miDownloadEpisode = new ToolStripMenuItem("Download", null, (s, e) => DownloadEntries(SelectedEpisodes().AsEnumerable().Reverse()));
			episodeMenu.Items.Add(miDownloadEpisode);
			episodeMenu.Items.Add(new ToolStripSeparator());
			episodeMenu.Items.Add("Mark as Read", null, (s, e) => MarkEpisodes(true));
			episodeMenu.Items.Add("Mark as Unread", null, (s, e) => MarkEpisodes(false));
			episodeMenu.Items.Add("Copy Link", null, (s, e) => CopyLinks(SelectedEpisodes().Select(x => x.Link)));
			episodeMenu.Opening += (s, e) =>
			{
				List<WebcomicEntry> list = SelectedEpisodes();
				e.Cancel = list.Count == 0;
				miDownloadEpisode.Enabled = list.Any(x => !string.IsNullOrEmpty(x.Link) && CanDownloadLink(x.Link));
			};

			SplitContainer split = new SplitContainer
			{
				Dock = DockStyle.Fill,
				Orientation = Orientation.Horizontal,
				SplitterWidth = 6
			};
			split.Panel1.Controls.Add(lvComics);
			split.Panel2.Controls.Add(lvEpisodes);
			bool splitPlaced = false;
			split.SizeChanged += (s, e) =>
			{
				int max = split.Height - split.Panel2MinSize - split.SplitterWidth;
				if (splitPlaced || max <= split.Panel1MinSize)
				{
					return;
				}
				split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(max, Math.Max(100, split.Height / 2)));
				splitPlaced = split.Height > 200;
			};

			Controls.Add(split);
			Controls.Add(top);
			ResumeLayout();
		}

		private static void SetupList(ListView lv)
		{
			lv.Dock = DockStyle.Fill;
			lv.View = View.Details;
			lv.FullRowSelect = true;
			lv.HideSelection = false;
			lv.OwnerDraw = true;
			lv.DrawColumnHeader += ThemeExtensions.ListView_DrawColumnHeader;
			lv.DrawItem += (s, e) => { };
			lv.DrawSubItem += (s, e) => e.DrawDefault = true;
			// The last column takes the remaining width, so no empty header strip is left
			lv.Resize += (s, e) => FillLastColumn(lv);
			lv.ColumnWidthChanged += (s, e) =>
			{
				if (e.ColumnIndex < lv.Columns.Count - 1)
				{
					FillLastColumn(lv);
				}
			};
		}

		private static void FillLastColumn(ListView lv)
		{
			if (lv.Columns.Count == 0)
			{
				return;
			}
			// -2 (LVSCW_AUTOSIZE_USEHEADER) makes the last column fill the rest, after the
			// control has placed its scroll bars; computing it from ClientSize was off by the vertical bar
			if (lv.IsHandleCreated)
			{
				lv.BeginInvoke(new Action(() =>
				{
					if (!lv.IsDisposed && lv.Columns.Count > 0)
					{
						lv.Columns[lv.Columns.Count - 1].Width = -2;
					}
				}));
			}
		}

		// The date an episode came out: from the feed, or when a check found it (not when the webcomic was added)
		private static DateTime? Released(Webcomic c, WebcomicEntry x)
		{
			if (x == null)
			{
				return null;
			}
			if (x.Published != null)
			{
				return x.Published;
			}
			return x.FoundAt > c.AddedAt.AddMinutes(1) ? x.FoundAt : (DateTime?)null;
		}

		private static Label MakeLabel(string text)
		{
			return new Label
			{
				Text = text,
				AutoSize = true,
				Anchor = AnchorStyles.Left,
				Margin = new Padding(0, 6, 6, 3)
			};
		}

		internal void EnsureInitialized()
		{
			if (initialized || DesignMode)
			{
				return;
			}
			initialized = true;
			BuildLayout();
			numInterval.Value = Math.Max(numInterval.Minimum, Math.Min(numInterval.Maximum, Program.Settings.WebcomicCheckMinutes));
			chkNotify.Checked = Program.Settings.WebcomicNotify;
			numInterval.ValueChanged += (s, e) =>
			{
				Program.Settings.WebcomicCheckMinutes = (int)numInterval.Value;
				Monitor.IntervalMinutes = (int)numInterval.Value;
			};
			chkNotify.CheckedChanged += (s, e) => Program.Settings.WebcomicNotify = chkNotify.Checked;
			this.Theme();
			Monitor.Changed += Monitor_Changed;
			FillComics();
		}

		protected override void OnVisibleChanged(EventArgs e)
		{
			base.OnVisibleChanged(e);
			if (Visible)
			{
				EnsureInitialized();
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				if (monitor != null)
				{
					monitor.Changed -= Monitor_Changed;
				}
				boldFont?.Dispose();
			}
			base.Dispose(disposing);
		}

		private void Monitor_Changed(object sender, EventArgs e)
		{
			// Checks change many webcomics in a row; refresh once
			if (refreshQueued)
			{
				return;
			}
			refreshQueued = true;
			BeginInvokeSafe(() =>
			{
				refreshQueued = false;
				FillComics();
			});
		}

		#region Lists

		private T Read<T>(Func<T> read)
		{
			lock (Monitor.Sync)
			{
				return read();
			}
		}

		private void FillComics()
		{
			List<Webcomic> list = Monitor.Webcomics.OrderByDescending(c => Read(() => c.UnseenCount) > 0).ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
			HashSet<Webcomic> selected = new HashSet<Webcomic>(SelectedComics());
			lvComics.BeginUpdate();
			try
			{
				lvComics.Items.Clear();
				foreach (Webcomic c in list)
				{
					ListViewItem item = Read(() =>
					{
						WebcomicEntry latest = c.Latest;
						int unseen = c.UnseenCount;
						string source = c.Source == WebcomicSource.Feed ? "Feed: " + UrlUtility.Host(c.FeedUrl) : c.Source == WebcomicSource.MangaDownloader ? "manga-downloader" : c.Source == WebcomicSource.Dosage ? "dosage: " + (DosageCatalog.Find(c.DosageName)?.Family ?? UrlUtility.Host(c.PageUrl)) : "Site: " + (DownloaderView.Manager.Catalog.FindSite(c.PageUrl)?.Name ?? UrlUtility.Host(c.PageUrl));
						if (c.AutoDownload)
						{
							source += " (auto-download)";
						}
						return new ListViewItem(new[]
						{
							c.Title,
							unseen > 0 ? unseen.ToString() : string.Empty,
							latest?.Title ?? string.Empty,
							FormatDate(Released(c, latest)),
							c.LastError != null ? "Failed: " + c.LastError : FormatDate(c.CheckedAt),
							source
						})
						{
							Tag = c,
							Font = unseen > 0 ? boldFont : Font,
							ForeColor = c.LastError != null ? Color.IndianRed : lvComics.ForeColor,
							ToolTipText = c.LastError
						};
					});
					item.Selected = selected.Contains(c);
					lvComics.Items.Add(item);
				}
			}
			finally
			{
				lvComics.EndUpdate();
				FillLastColumn(lvComics);
			}
			lvComics.ShowItemToolTips = true;
			FillEpisodes();
			UpdateStatus();
		}

		private void FillEpisodes()
		{
			List<Webcomic> comics = SelectedComics();
			HashSet<WebcomicEntry> selected = new HashSet<WebcomicEntry>(SelectedEpisodes());
			lvEpisodes.BeginUpdate();
			try
			{
				lvEpisodes.Items.Clear();
				if (comics.Count == 1)
				{
					Webcomic c = comics[0];
					// Very long chapter lists: the newest 500 are plenty to browse
					List<ListViewItem> items = Read(() => c.Entries.Take(500).Select(x => new ListViewItem(new[]
					{
						x.Title,
						FormatDate(Released(c, x))
					})
					{
						Tag = x,
						Font = x.Seen ? Font : boldFont,
						Selected = selected.Contains(x)
					}).ToList());
					lvEpisodes.Items.AddRange(items.ToArray());
				}
			}
			finally
			{
				lvEpisodes.EndUpdate();
				FillLastColumn(lvEpisodes);
			}
		}

		private void UpdateStatus()
		{
			if (adding)
			{
				lblStatus.Text = "Looking for the webcomic's feed…";
			}
			else if (Monitor.IsChecking)
			{
				lblStatus.Text = "Checking for new episodes…";
			}
			else if (lvComics.Items.Count == 0)
			{
				lblStatus.Text = "Paste the link of a webcomic (or of its RSS feed) and click Follow, or pick one of about 1900 from the Comic List.";
			}
			else
			{
				lblStatus.Text = string.Empty;
			}
			btCheck.Enabled = !Monitor.IsChecking && lvComics.Items.Count > 0;
			btAdd.Enabled = !adding;
		}

		private static string FormatDate(DateTime? utc)
		{
			if (utc == null)
			{
				return string.Empty;
			}
			DateTime local = utc.Value.ToLocalTime();
			return local.Date == DateTime.Today ? local.ToShortTimeString() : local.ToShortDateString();
		}

		private List<Webcomic> SelectedComics()
		{
			return lvComics.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<Webcomic>().ToList();
		}

		private List<WebcomicEntry> SelectedEpisodes()
		{
			return lvEpisodes.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<WebcomicEntry>().ToList();
		}

		private void ComicRenamed(object sender, LabelEditEventArgs e)
		{
			if (string.IsNullOrWhiteSpace(e.Label))
			{
				e.CancelEdit = true;
				return;
			}
			if (lvComics.Items[e.Item].Tag is Webcomic c)
			{
				string title = e.Label.Trim();
				Monitor.Update(() => c.Title = title);
			}
		}

		#endregion

		#region Actions

		private void AddWebcomic()
		{
			string url = txtUrl.Text.Trim();
			if (adding)
			{
				return;
			}
			if (url.Length == 0)
			{
				MessageBox.Show(this, "Paste the link (URL) of a webcomic's page, or of its RSS or Atom feed.\n\nComicRack finds the comic's feed by itself. Sites without a feed can be followed when a download module supports them (the page listing all chapters), or when the comic is in the Comic List (about 1900 webcomics, from the dosage project).", "Webcomics", MessageBoxButtons.OK, MessageBoxIcon.Information);
				txtUrl.Focus();
				return;
			}
			adding = true;
			UpdateStatus();
			Task.Run(() => Monitor.Add(url, CancellationToken.None)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				adding = false;
				if (t.Exception != null)
				{
					Exception e = t.Exception.GetBaseException();
					string message = e is WebcomicException ? e.Message : "The webcomic could not be added:\n" + e.Message;
					UpdateStatus();
					MessageBox.Show(this, message, "Webcomics", MessageBoxButtons.OK, MessageBoxIcon.Information);
					return;
				}
				txtUrl.Clear();
				FillComics();
				foreach (ListViewItem item in lvComics.Items)
				{
					item.Selected = item.Tag == t.Result;
					if (item.Selected)
					{
						item.EnsureVisible();
					}
				}
			}));
		}

		private void CheckNow(List<Webcomic> list)
		{
			list = list ?? Monitor.Webcomics;
			Task.Run(() => Monitor.Check(list));
			UpdateStatus();
		}

		private void RemoveSelected()
		{
			List<Webcomic> list = SelectedComics();
			if (list.Count == 0)
			{
				return;
			}
			string what = list.Count == 1 ? $"\"{list[0].Title}\"" : $"these {list.Count} webcomics";
			if (MessageBox.Show(this, $"Stop following {what}?", "Webcomics", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
			{
				return;
			}
			list.ForEach(Monitor.Remove);
		}

		private void MarkEpisodes(bool seen)
		{
			List<WebcomicEntry> list = SelectedEpisodes();
			Monitor.Update(() => list.ForEach(x => x.Seen = seen));
		}

		private void OpenEntries(IEnumerable<WebcomicEntry> entries)
		{
			List<WebcomicEntry> list = entries.ToList();
			OpenLinks(list.Select(x => x.Link));
			Monitor.Update(() => list.ForEach(x => x.Seen = true));
		}

		private void ShowComicList()
		{
			using (DosageListDialog dialog = new DosageListDialog())
			{
				if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedComics.Count == 0)
				{
					return;
				}
				if (dialog.DownloadArchive)
				{
					DownloadArchives(dialog.SelectedComics);
				}
				else
				{
					FollowDosage(dialog.SelectedComics);
				}
			}
		}

		private void FollowDosage(IList<DosageComic> comics)
		{
			if (adding)
			{
				return;
			}
			adding = true;
			UpdateStatus();
			Task.Run(() =>
			{
				List<Webcomic> added = new List<Webcomic>();
				List<string> errors = new List<string>();
				foreach (DosageComic comic in comics)
				{
					try
					{
						added.Add(Monitor.AddDosage(comic, CancellationToken.None));
					}
					catch (Exception e)
					{
						errors.Add(comic.Title + ": " + e.GetBaseException().Message);
					}
				}
				return Tuple.Create(added, errors);
			}).ContinueWith(t => BeginInvokeSafe(() =>
			{
				adding = false;
				FillComics();
				HashSet<Webcomic> added = new HashSet<Webcomic>(t.Result.Item1);
				foreach (ListViewItem item in lvComics.Items)
				{
					item.Selected = item.Tag is Webcomic w && added.Contains(w);
					if (item.Selected)
					{
						item.EnsureVisible();
					}
				}
				UpdateStatus();
				if (t.Result.Item2.Count > 0)
				{
					MessageBox.Show(this, string.Join("\n", t.Result.Item2.Take(10)), "Webcomics", MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
			}));
		}

		// Every strip of the comic, packed into books of 100 strips
		private void DownloadArchives(IEnumerable<DosageComic> comics)
		{
			List<DosageComic> list = comics.Distinct().ToList();
			if (list.Count == 0)
			{
				return;
			}
			DownloaderView.AddAsking(this, list.Select(DosageLinks.ArchiveLink), DownloaderView.OptionsFromSettings());
			ShowDownloads();
		}

		private void DownloadEntries(IEnumerable<WebcomicEntry> entries)
		{
			List<WebcomicEntry> list = entries.Where(x => !string.IsNullOrEmpty(x.Link) && CanDownloadLink(x.Link)).ToList();
			if (list.Count == 0)
			{
				return;
			}
			DownloaderView.AddAsking(this, list.Select(x => x.Link), DownloaderView.OptionsFromSettings());
			Monitor.Update(() => list.ForEach(x => x.Seen = true));
			ShowDownloads();
		}

		private void ShowDownloads()
		{
			Control parent = Parent;
			while (parent != null && !(parent is DownloaderView))
			{
				parent = parent.Parent;
			}
			(parent as DownloaderView)?.ShowSection(webcomics: false);
		}

		// A site module supports it, or it is a chapter that manga-downloader found
		private static bool CanDownloadLink(string link)
		{
			return link.Contains(MangaDownloaderTool.ChapterFragment) || DosageLinks.IsDosageLink(link) || DownloaderView.Manager.Catalog.FindSite(link) != null;
		}

		private bool CanDownload(Webcomic c)
		{
			WebcomicEntry latest = Read(() => c.Latest);
			string link = latest?.Link ?? c.PageUrl;
			return CanDownloadLink(link);
		}

		private void OpenLinks(IEnumerable<string> links)
		{
			foreach (string link in links.Where(l => !string.IsNullOrEmpty(l)).Take(10))
			{
				try
				{
					Process.Start(link);
				}
				catch (Exception)
				{
				}
			}
		}

		private static void CopyLinks(IEnumerable<string> links)
		{
			string text = string.Join(Environment.NewLine, links.Where(l => !string.IsNullOrEmpty(l)));
			if (text.Length > 0)
			{
				Clipboard.SetText(text);
			}
		}

		#endregion

		private void BeginInvokeSafe(Action action)
		{
			if (IsDisposed || !IsHandleCreated)
			{
				return;
			}
			try
			{
				BeginInvoke(action);
			}
			catch (InvalidOperationException)
			{
			}
		}
	}
}
