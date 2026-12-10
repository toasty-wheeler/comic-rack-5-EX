using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using cYo.Common.Windows.Forms.Theme;
using cYo.Projects.ComicRack.Downloader;
using cYo.Projects.ComicRack.Viewer.Dialogs;

namespace cYo.Projects.ComicRack.Viewer.Views
{
	// "Downloads" tab: paste a gallery/series URL and it is downloaded with the HDoujin Downloader
	// site modules, packed into the chosen format and added to the library.
	public class DownloaderView : SubView
	{
		private static DownloadManager manager;

		private readonly Dictionary<DownloadJob, ListViewItem> items = new Dictionary<DownloadJob, ListViewItem>();

		private readonly TextBox txtUrl = new TextBox();

		private readonly Button btPaste = new Button();

		private readonly Button btDownload = new Button();

		private readonly ComboBox cbFormat = new ComboBox();

		private readonly TextBox txtFolder = new TextBox();

		private readonly Button btBrowse = new Button();

		private readonly CheckBox chkAddToLibrary = new CheckBox();

		private readonly CheckBox chkOpen = new CheckBox();

		private readonly CheckBox chkChapters = new CheckBox();

		private readonly CheckBox chkClipboard = new CheckBox();

		private readonly CheckBox chkWebP = new CheckBox();

		private readonly NumericUpDown numWebPQuality = new NumericUpDown();

		private readonly ToolTip toolTip = new ToolTip { AutoPopDelay = 30000, InitialDelay = 300 };

		private const string WebPHelp =
			"Re-encodes downloaded JPEG and PNG pages as WebP, usually about half the size.\n" +
			"A page is only replaced when the WebP file is smaller. Pages that are already WebP,\n" +
			"GIFs and transparent PNGs are kept as they are. Not used for PDF.\n\n" +
			"Quality (Q) is an encoder setting, not a percentage of quality or of savings:\n" +
			"  Q60-70   ~62-67% smaller, softer detail and some artefacts on line art\n" +
			"  Q75      ~60% smaller, good for reading on phones and tablets\n" +
			"  Q80      ~52% smaller, no visible difference at normal zoom (recommended)\n" +
			"  Q85      ~41% smaller, for close inspection or large screens\n" +
			"  Q90      ~23% smaller, near-archival\n" +
			"  Q95-100  little or no saving; pages that would get bigger are kept as downloaded\n\n" +
			"Savings are typical figures from the ComicRack WebP Optimizer plugin; scans that\n" +
			"were already heavily compressed save less. Converted pages cannot be restored to the original.";

		private readonly LinkLabel lnkSites = new LinkLabel();

		private readonly LinkLabel lnkUpdate = new LinkLabel();

		private readonly LinkLabel lnkExtension = new LinkLabel();

		private readonly LinkLabel lnkTool = new LinkLabel();

		private readonly LinkLabel lnkComicsTool = new LinkLabel();

		private readonly LinkLabel lnkKapowarr = new LinkLabel();

		private readonly ListView lvJobs = new ListView();

		private readonly TextBox txtLog = new TextBox();

		// Shown under the list when the selected download failed on a Cloudflare check
		private readonly TableLayoutPanel browserBar = new TableLayoutPanel();

		private readonly Label lblBrowser = new Label();

		private readonly Button btBrowser = new Button();

		private readonly ContextMenuStrip jobMenu = new ContextMenuStrip();

		private readonly Timer clipboardTimer = new Timer { Interval = 1000 };

		private readonly Timer logTimer = new Timer { Interval = 500 };

		private string lastClipboard;

		private static readonly (OutputFormat Format, string Text)[] formats =
		{
			(OutputFormat.Cbz, "CBZ - Comic Book ZIP (recommended)"),
			(OutputFormat.Cb7, "CB7 - Comic Book 7-Zip"),
			(OutputFormat.Cbt, "CBT - Comic Book TAR"),
			(OutputFormat.Pdf, "PDF Document"),
			(OutputFormat.Folder, "Image folder")
		};

		public static string UserModulesFolder => Path.Combine(Program.Paths.ApplicationDataPath, "DownloaderModules");

		public static string BundledModulesFolder => Path.Combine(Application.StartupPath, "DownloaderModules");

		// ComicRack's copy of manga-downloader
		public static string ToolFolder => Path.Combine(Program.Paths.ApplicationDataPath, "Tools", "manga-downloader");

		// ComicRack's copy of comics-downloader
		public static string ComicsToolFolder => Path.Combine(Program.Paths.ApplicationDataPath, "Tools", "comics-downloader");

		public static string BrowserExtensionFolder => Path.Combine(Application.StartupPath, "BrowserExtension");

		private static BrowserBridge browserBridge;

		// queue.manga, database.db, backup.manga and backups\
		public static string StoreFolder => Path.Combine(Program.Paths.ApplicationDataPath, "Downloader");

		// Saves the download list when ComicRack closes (without starting the downloader)
		public static void SaveDownloads()
		{
			manager?.SaveNow();
		}

		public static DownloadManager Manager
		{
			get
			{
				if (manager == null)
				{
					MangaDownloaderTool.ToolFolder = ToolFolder;
					ComicsDownloaderTool.ToolFolder = ComicsToolFolder;
					// The list and history are kept like HDoujin Downloader keeps them (queue.manga, database.db, backups)
					DownloaderStore store = new DownloaderStore(StoreFolder);
					manager = new DownloadManager(() => new ModuleCatalog(UserModulesFolder, BundledModulesFolder))
					{
						// Stops the same gallery or chapter from being downloaded twice
						History = new DownloadHistory(store, Path.Combine(Program.Paths.ApplicationDataPath, "DownloadHistory.json"))
						{
							LibraryBooks = () => Program.Database?.Books.ToArray()
								.Where(b => b.IsLinked && !string.IsNullOrWhiteSpace(b.Web))
								.Select(b => new KeyValuePair<string, string>(b.Web, b.FilePath))
								?? Enumerable.Empty<KeyValuePair<string, string>>()
						}
					};
					// Handled here rather than by the view, which may never be opened (browser downloads)
					manager.JobCompleted += Manager_JobCompleted;
					// A webcomic's episodes go into its web comic file (.cbw), whichever downloader fetches them
					manager.ArchiveFor = url => WebcomicsView.Monitor.ArchiveFor(url);
					// The list is kept between runs
					manager.UseStore(store, Path.Combine(Program.Paths.ApplicationDataPath, "Downloads.json"));
				}
				return manager;
			}
		}

		public static string DefaultOutputFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Comics", "Downloads");

		// Download options as last chosen on the Downloads tab
		public static DownloadOptions OptionsFromSettings()
		{
			string folder = Program.Settings.DownloaderOutputFolder;
			return new DownloadOptions
			{
				OutputFolder = string.IsNullOrEmpty(folder) ? DefaultOutputFolder : folder,
				Format = Enum.TryParse(Program.Settings.DownloaderFormat, true, out OutputFormat f) ? f : OutputFormat.Cbz,
				WebPQuality = Program.Settings.DownloaderWebP ? Program.Settings.DownloaderWebPQuality : 0
			};
		}

		// Lets the ComicRack browser extension send pages to ComicRack (127.0.0.1 only)
		public static void StartBrowserBridge()
		{
			if (browserBridge != null)
			{
				return;
			}
			try
			{
				BrowserBridge bridge = new BrowserBridge(Manager, OptionsFromSettings)
				{
					AppVersion = Application.ProductVersion
				};
				bridge.Start();
				browserBridge = bridge;
			}
			catch (Exception)
			{
				// Port in use (e.g. a second copy of ComicRack); the extension shows ComicRack as not running
			}
		}

		// The controls are built the first time the tab is shown, so the tab costs nothing at startup
		private bool initialized;

		// The tab holds two foldable halves: downloads on top, followed webcomics below
		private CollapsibleSplit sections;

		private WebcomicsView webcomicsView;

		public DownloaderView()
		{
			// No caption bar: the section headers name the two halves
		}

		private void BuildLayout()
		{
			SuspendLayout();

			TableLayoutPanel top = new TableLayoutPanel
			{
				Dock = DockStyle.Top,
				AutoSize = true,
				ColumnCount = 5,
				RowCount = 3,
				Padding = new Padding(0, 0, 0, 6)
			};
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

			top.Controls.Add(MakeLabel("Gallery URL:"), 0, 0);
			txtUrl.Dock = DockStyle.Fill;
			txtUrl.Margin = new Padding(3, 4, 3, 3);
			txtUrl.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Enter)
				{
					e.SuppressKeyPress = true;
					StartDownload(txtUrl.Text);
				}
			};
			top.Controls.Add(txtUrl, 1, 0);
			top.SetColumnSpan(txtUrl, 2);
			btPaste.Text = "Paste && Download";
			btPaste.AutoSize = true;
			btPaste.Click += (s, e) => StartDownload(Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty);
			top.Controls.Add(btPaste, 3, 0);
			btDownload.Text = "Download";
			btDownload.AutoSize = true;
			btDownload.Click += (s, e) => StartDownload(txtUrl.Text);
			top.Controls.Add(btDownload, 4, 0);

			top.Controls.Add(MakeLabel("Save as:"), 0, 1);
			cbFormat.DropDownStyle = ComboBoxStyle.DropDownList;
			cbFormat.Dock = DockStyle.Fill;
			cbFormat.Items.AddRange(formats.Select(f => (object)f.Text).ToArray());
			top.Controls.Add(cbFormat, 1, 1);
			txtFolder.Dock = DockStyle.Fill;
			txtFolder.Margin = new Padding(3, 4, 3, 3);
			top.Controls.Add(txtFolder, 2, 1);
			btBrowse.Text = "Folder…";
			btBrowse.AutoSize = true;
			btBrowse.Click += (s, e) => BrowseFolder();
			top.Controls.Add(btBrowse, 3, 1);

			FlowLayoutPanel options = new FlowLayoutPanel
			{
				Dock = DockStyle.Fill,
				AutoSize = true,
				WrapContents = true,
				Margin = new Padding(0)
			};
			chkAddToLibrary.Text = "Add to library";
			chkOpen.Text = "Open when finished";
			chkChapters.Text = "Choose chapters";
			chkClipboard.Text = "Watch clipboard for links";
			foreach (CheckBox cb in new[] { chkAddToLibrary, chkOpen, chkChapters, chkClipboard })
			{
				cb.AutoSize = true;
				cb.Margin = new Padding(3, 4, 12, 3);
				options.Controls.Add(cb);
			}
			chkClipboard.CheckedChanged += (s, e) =>
			{
				lastClipboard = SafeClipboardText();
				clipboardTimer.Enabled = chkClipboard.Checked;
			};
			chkWebP.Text = "Convert pages to WebP";
			chkWebP.AutoSize = true;
			chkWebP.Margin = new Padding(3, 4, 3, 3);
			options.Controls.Add(chkWebP);
			Label lblQuality = MakeLabel("Quality:");
			lblQuality.Margin = new Padding(0, 5, 0, 3);
			options.Controls.Add(lblQuality);
			numWebPQuality.Minimum = 50;
			numWebPQuality.Maximum = 100;
			numWebPQuality.Width = 50;
			numWebPQuality.Margin = new Padding(3, 2, 12, 3);
			options.Controls.Add(numWebPQuality);
			foreach (Control c in new Control[] { chkWebP, lblQuality, numWebPQuality })
			{
				toolTip.SetToolTip(c, WebPHelp);
			}
			chkWebP.CheckedChanged += (s, e) => numWebPQuality.Enabled = chkWebP.Checked;
			lnkSites.AutoSize = true;
			lnkSites.Margin = new Padding(12, 5, 6, 3);
			lnkSites.LinkClicked += (s, e) => ShowSupportedSites();
			lnkUpdate.Text = "Update site modules";
			lnkUpdate.AutoSize = true;
			lnkUpdate.Margin = new Padding(6, 5, 6, 3);
			lnkUpdate.LinkClicked += (s, e) => UpdateModules();
			lnkExtension.Text = "Edge extension…";
			lnkExtension.AutoSize = true;
			lnkExtension.Margin = new Padding(6, 5, 6, 3);
			lnkExtension.LinkClicked += (s, e) => ShowBrowserExtensionHelp();
			options.Controls.Add(lnkSites);
			options.Controls.Add(lnkUpdate);
			options.Controls.Add(lnkExtension);
			lnkTool.AutoSize = true;
			lnkTool.Margin = new Padding(6, 5, 6, 3);
			lnkTool.LinkClicked += (s, e) => ManageTool();
			UpdateToolLink();
			options.Controls.Add(lnkTool);
			lnkComicsTool.AutoSize = true;
			lnkComicsTool.Margin = new Padding(6, 5, 6, 3);
			lnkComicsTool.LinkClicked += (s, e) => ManageComicsTool();
			UpdateComicsToolLink();
			options.Controls.Add(lnkComicsTool);
			lnkKapowarr.Text = "Kapowarr…";
			lnkKapowarr.AutoSize = true;
			lnkKapowarr.Margin = new Padding(6, 5, 6, 3);
			lnkKapowarr.LinkClicked += (s, e) => ShowKapowarr();
			options.Controls.Add(lnkKapowarr);
			top.Controls.Add(options, 0, 2);
			top.SetColumnSpan(options, 5);

			lvJobs.Dock = DockStyle.Fill;
			lvJobs.View = View.Details;
			lvJobs.FullRowSelect = true;
			lvJobs.HideSelection = false;
			lvJobs.OwnerDraw = true;
			lvJobs.Columns.Add("Title", 360);
			lvJobs.Columns.Add("Site", 140);
			lvJobs.Columns.Add("Progress", 140);
			lvJobs.Columns.Add("Status", 260);
			lvJobs.DrawColumnHeader += ThemeExtensions.ListView_DrawColumnHeader;
			lvJobs.DrawItem += (s, e) => { };
			lvJobs.DrawSubItem += DrawJobSubItem;
			lvJobs.SelectedIndexChanged += (s, e) => UpdateLog();
			lvJobs.DoubleClick += (s, e) =>
			{
				// A download blocked by a Cloudflare check opens its page instead
				if (SelectedJobs().FirstOrDefault() is DownloadJob job && job.NeedsBrowser && job.OutputFiles.Length == 0)
				{
					OpenSelectedInBrowser();
				}
				else
				{
					OpenSelected();
				}
			};
			lvJobs.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Delete)
				{
					SelectedJobs().ToList().ForEach(Manager.Remove);
				}
			};
			lvJobs.ContextMenuStrip = jobMenu;

			jobMenu.Items.Add("Open", null, (s, e) => OpenSelected());
			jobMenu.Items.Add("Show in Folder", null, (s, e) => ShowSelectedInFolder());
			jobMenu.Items.Add("Open Page in Browser", null, (s, e) => OpenSelectedInBrowser());
			jobMenu.Items.Add(new ToolStripSeparator());
			jobMenu.Items.Add("Retry", null, (s, e) => SelectedJobs().ToList().ForEach(Manager.Retry));
			jobMenu.Items.Add("Cancel", null, (s, e) => SelectedJobs().ToList().ForEach(j => j.Cancel()));
			jobMenu.Items.Add("Remove", null, (s, e) => SelectedJobs().ToList().ForEach(Manager.Remove));
			jobMenu.Items.Add("Copy URL", null, (s, e) =>
			{
				string urls = string.Join(Environment.NewLine, SelectedJobs().Select(j => j.Url));
				if (urls.Length > 0)
				{
					Clipboard.SetText(urls);
				}
			});
			jobMenu.Items.Add("Add as Web Comic…", null, (s, e) =>
			{
				DownloadJob job = SelectedJobs().FirstOrDefault();
				if (job != null)
				{
					AddWebComic(job.Url);
				}
			});
			jobMenu.Items.Add(new ToolStripSeparator());
			jobMenu.Items.Add("Clear Finished", null, (s, e) => Manager.ClearFinished());
			jobMenu.Items.Add(new ToolStripSeparator());
			jobMenu.Items.Add("Import from HDoujin Downloader…", null, (s, e) => ImportHDoujin());
			jobMenu.Items.Add("Open Download List Folder", null, (s, e) =>
			{
				try
				{
					Directory.CreateDirectory(StoreFolder);
					Process.Start(StoreFolder);
				}
				catch (Exception)
				{
				}
			});

			txtLog.Dock = DockStyle.Fill;
			txtLog.Multiline = true;
			txtLog.ReadOnly = true;
			txtLog.ScrollBars = ScrollBars.Vertical;
			txtLog.Font = new Font(FontFamily.GenericMonospace, 8.25f);

			SplitContainer split = new SplitContainer
			{
				Dock = DockStyle.Fill,
				Orientation = Orientation.Horizontal,
				SplitterWidth = 6
			};
			split.Panel1.Controls.Add(lvJobs);
			browserBar.Dock = DockStyle.Bottom;
			browserBar.AutoSize = true;
			browserBar.ColumnCount = 2;
			browserBar.RowCount = 1;
			browserBar.Padding = new Padding(0, 4, 0, 0);
			browserBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			browserBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			browserBar.Visible = false;
			lblBrowser.AutoSize = true;
			lblBrowser.Anchor = AnchorStyles.Left | AnchorStyles.Right;
			lblBrowser.Margin = new Padding(0, 3, 6, 3);
			lblBrowser.Text = "This site shows a Cloudflare check that ComicRack can't pass. Open the page, pass the check if it appears, then click the ComicRack extension's button.";
			btBrowser.Text = "Open in Browser";
			btBrowser.AutoSize = true;
			btBrowser.Click += (s, e) => OpenSelectedInBrowser();
			browserBar.Controls.Add(lblBrowser, 0, 0);
			browserBar.Controls.Add(btBrowser, 1, 0);
			split.Panel1.Controls.Add(browserBar);
			split.Panel2.Controls.Add(txtLog);
			// The view can be created while hidden or tiny, so only place the splitter once there is room for it
			bool splitPlaced = false;
			split.SizeChanged += (s, e) =>
			{
				int max = split.Height - split.Panel2MinSize - split.SplitterWidth;
				if (splitPlaced || max <= split.Panel1MinSize)
					return;
				split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(max, Math.Max(100, split.Height * 2 / 3)));
				splitPlaced = split.Height > 200;
			};

			sections = new CollapsibleSplit("Downloads", "Webcomics") { Dock = DockStyle.Fill };
			Panel downloads = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
			downloads.Controls.Add(split);
			downloads.Controls.Add(top);
			sections.First.Content.Add(downloads);
			webcomicsView = new WebcomicsView { Dock = DockStyle.Fill, Main = Main };
			Panel webcomics = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
			webcomics.Controls.Add(webcomicsView);
			sections.Second.Content.Add(webcomics);
			webcomicsView.EnsureInitialized();
			sections.First.Collapsed = Program.Settings.DownloadsSectionCollapsed;
			sections.Second.Collapsed = Program.Settings.WebcomicsSectionCollapsed;
			sections.Ratio = Program.Settings.DownloadsSectionRatio;
			sections.LayoutChanged += (s, e) =>
			{
				Program.Settings.DownloadsSectionCollapsed = sections.First.Collapsed;
				Program.Settings.WebcomicsSectionCollapsed = sections.Second.Collapsed;
				Program.Settings.DownloadsSectionRatio = sections.Ratio;
			};
			WebcomicsView.UnseenChanged += Webcomics_UnseenChanged;
			UpdateWebcomicsBadge();
			Controls.Add(sections);

			clipboardTimer.Tick += (s, e) => CheckClipboard();
			logTimer.Tick += (s, e) => UpdateLog();
			ResumeLayout();
		}

		private void Webcomics_UnseenChanged(object sender, EventArgs e)
		{
			BeginInvokeSafe(UpdateWebcomicsBadge);
		}

		private void UpdateWebcomicsBadge()
		{
			if (sections == null)
			{
				return;
			}
			int unseen = WebcomicsView.UnseenCount;
			sections.Second.Badge = unseen > 0 ? $"{unseen} new" : null;
		}

		// Opens the Downloads or the Webcomics half (a folded half is unfolded)
		public void ShowSection(bool webcomics)
		{
			EnsureInitialized();
			(webcomics ? sections.Second : sections.First).Collapsed = false;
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

		private void EnsureInitialized()
		{
			if (initialized || DesignMode)
			{
				return;
			}
			initialized = true;
			BuildLayout();
			LoadSettings();
			this.Theme();
			if (ThemeManager.IsDarkModeEnabled)
			{
				foreach (LinkLabel link in new[] { lnkSites, lnkUpdate, lnkExtension, lnkTool, lnkComicsTool, lnkKapowarr })
				{
					link.LinkColor = Color.FromArgb(110, 170, 255);
					link.ActiveLinkColor = Color.FromArgb(160, 200, 255);
					link.VisitedLinkColor = link.LinkColor;
					link.DisabledLinkColor = Color.Gray;
				}
			}
			// Status column takes the remaining width, so no empty header strip is left
			lvJobs.Resize += (s, e) => FillLastColumn();
			FillLastColumn();
			Manager.JobAdded += Manager_JobAdded;
			Manager.JobChanged += Manager_JobChanged;
			Manager.JobRemoved += Manager_JobRemoved;
			Manager.SelectChapters = SelectChapters;
			foreach (DownloadJob job in Manager.Jobs)
			{
				AddItem(job);
			}
			logTimer.Start();
			Task.Run(() => Manager.Catalog).ContinueWith(t => BeginInvokeSafe(UpdateSitesLink));
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				if (initialized)
				{
					SaveSettings();
				}
				if (manager != null)
				{
					manager.JobAdded -= Manager_JobAdded;
					manager.JobChanged -= Manager_JobChanged;
					manager.JobRemoved -= Manager_JobRemoved;
				}
				WebcomicsView.UnseenChanged -= Webcomics_UnseenChanged;
				clipboardTimer.Dispose();
				logTimer.Dispose();
				toolTip.Dispose();
			}
			base.Dispose(disposing);
		}

		protected override void OnVisibleChanged(EventArgs e)
		{
			base.OnVisibleChanged(e);
			if (Visible)
			{
				if (initialized)
				{
					// The library folder may have been chosen elsewhere (empty library guide)
					string folder = Program.Settings.DownloaderOutputFolder;
					txtFolder.Text = string.IsNullOrEmpty(folder) ? DefaultOutputFolder : folder;
				}
				EnsureInitialized();
			}
			else if (initialized)
			{
				SaveSettings();
			}
		}

		private void LoadSettings()
		{
			string folder = Program.Settings.DownloaderOutputFolder;
			txtFolder.Text = string.IsNullOrEmpty(folder) ? DefaultOutputFolder : folder;
			OutputFormat format = Enum.TryParse(Program.Settings.DownloaderFormat, true, out OutputFormat f) ? f : OutputFormat.Cbz;
			cbFormat.SelectedIndex = Math.Max(0, Array.FindIndex(formats, x => x.Format == format));
			chkAddToLibrary.Checked = Program.Settings.DownloaderAddToLibrary;
			chkOpen.Checked = Program.Settings.DownloaderOpenWhenDone;
			chkChapters.Checked = Program.Settings.DownloaderSelectChapters;
			chkClipboard.Checked = Program.Settings.DownloaderWatchClipboard;
			numWebPQuality.Value = Math.Max(numWebPQuality.Minimum, Math.Min(numWebPQuality.Maximum, Program.Settings.DownloaderWebPQuality));
			chkWebP.Checked = Program.Settings.DownloaderWebP;
			numWebPQuality.Enabled = chkWebP.Checked;
			// Browser downloads finish without this tab, so the choices are saved right away
			foreach (CheckBox cb in new[] { chkAddToLibrary, chkOpen, chkChapters, chkClipboard, chkWebP })
			{
				cb.CheckedChanged += (s, e) => SaveSettings();
			}
			numWebPQuality.ValueChanged += (s, e) => SaveSettings();
			cbFormat.SelectedIndexChanged += (s, e) => SaveSettings();
			txtFolder.Leave += (s, e) => SaveSettings();
		}

		private void SaveSettings()
		{
			Program.Settings.DownloaderOutputFolder = txtFolder.Text;
			Program.Settings.DownloaderFormat = CurrentFormat.ToString();
			Program.Settings.DownloaderAddToLibrary = chkAddToLibrary.Checked;
			Program.Settings.DownloaderOpenWhenDone = chkOpen.Checked;
			Program.Settings.DownloaderSelectChapters = chkChapters.Checked;
			Program.Settings.DownloaderWatchClipboard = chkClipboard.Checked;
			Program.Settings.DownloaderWebP = chkWebP.Checked;
			Program.Settings.DownloaderWebPQuality = (int)numWebPQuality.Value;
		}

		private OutputFormat CurrentFormat => formats[Math.Max(0, cbFormat.SelectedIndex)].Format;

		private DownloadOptions CurrentOptions()
		{
			return new DownloadOptions
			{
				OutputFolder = txtFolder.Text.Trim(),
				Format = CurrentFormat,
				WebPQuality = chkWebP.Checked ? (int)numWebPQuality.Value : 0
			};
		}

		// Accepts one or more URLs (one per line or separated by spaces)
		public void StartDownload(string text)
		{
			List<string> urls = (text ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
				.Where(u => Uri.TryCreate(u.Trim(), UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
				.Distinct()
				.ToList();
			if (urls.Count == 0)
			{
				MessageBox.Show(this, "Please enter or copy the link (URL) of a gallery, chapter or series page.", "Downloads", MessageBoxButtons.OK, MessageBoxIcon.Information);
				txtUrl.Focus();
				return;
			}
			SaveSettings();
			// An RSS or Atom feed isn't a gallery: it becomes a web comic
			string feed = urls.FirstOrDefault(LooksLikeFeed);
			if (feed != null)
			{
				urls.Remove(feed);
				txtUrl.Clear();
				AddWebComic(feed);
			}
			txtUrl.Clear();
			AddAsking(this, urls, CurrentOptions());
		}

		// Queues the links; those downloaded before or already in the list are queued again only
		// when the user says so
		public static void AddAsking(IWin32Window owner, IEnumerable<string> urls, DownloadOptions options)
		{
			List<string> again = new List<string>();
			List<string> reasons = new List<string>();
			foreach (string url in urls)
			{
				try
				{
					Manager.Add(url, options);
				}
				catch (DuplicateDownloadException e)
				{
					again.Add(url);
					reasons.Add(e.Message);
				}
			}
			if (again.Count > 0)
			{
				string question = again.Count == 1
					? reasons[0] + "\n\nDownload it again?"
					: $"{again.Count} of these links were downloaded before or are already in the list:\n\n" + string.Join("\n\n", reasons.Take(5))
						+ (again.Count > 5 ? $"\n\n…and {again.Count - 5} more" : string.Empty) + "\n\nDownload them again?";
				if (MessageBox.Show(owner, question, "Already downloaded", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
				{
					again.ForEach(url => Manager.Add(url, options, force: true));
				}
			}
		}

		private static bool LooksLikeFeed(string url)
		{
			string path = new Uri(url).AbsolutePath.ToLowerInvariant().TrimEnd('/');
			return path.EndsWith(".rss") || path.EndsWith(".atom") || path.EndsWith("/rss.xml") || path.EndsWith("/atom.xml") || path.EndsWith("/feed.xml")
				|| path.EndsWith("/feed") || path.EndsWith("/rss") || path.EndsWith("/feed/atom") || path.EndsWith("/feed/rss");
		}

		private void AddWebComic(string url)
		{
			SaveSettings();
			WebComicDialog.Show(FindForm(), Uri.TryCreate(url, UriKind.Absolute, out _) ? url : null);
		}

		private void BrowseFolder()
		{
			using (FolderBrowserDialog dlg = new FolderBrowserDialog { SelectedPath = txtFolder.Text, Description = "Folder for downloaded books" })
			{
				if (dlg.ShowDialog(this) == DialogResult.OK)
				{
					txtFolder.Text = dlg.SelectedPath;
					SaveSettings();
				}
			}
		}

		#region Job list

		// HDoujin Downloader's download list and history, read from its folder (which isn't changed)
		private void ImportHDoujin()
		{
			string folder;
			using (FolderBrowserDialog dlg = new FolderBrowserDialog { Description = "Choose the HDoujin Downloader folder (the one with queue.manga and database.db)", ShowNewFolderButton = false })
			{
				if (dlg.ShowDialog(this) != DialogResult.OK)
				{
					return;
				}
				folder = dlg.SelectedPath;
			}
			if (!File.Exists(Path.Combine(folder, "queue.manga")) && !File.Exists(Path.Combine(folder, "database.db")))
			{
				MessageBox.Show(this, "That folder has no HDoujin Downloader download list (queue.manga) or history (database.db).", "Import", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}
			Cursor = Cursors.WaitCursor;
			Task.Run(() => Manager.ImportHDoujin(folder)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				Cursor = Cursors.Default;
				if (t.IsFaulted)
				{
					MessageBox.Show(this, "The import failed: " + t.Exception.GetBaseException().Message, "Import", MessageBoxButtons.OK, MessageBoxIcon.Error);
					return;
				}
				DownloadManager.ImportSummary r = t.Result;
				string text = $"Added {r.Downloads} downloads to the list"
					+ (r.AlreadyListed > 0 ? $" ({r.AlreadyListed} were already in it)" : string.Empty)
					+ $".\n{r.History} downloads were added to the history, so they won't be downloaded again."
					+ (r.HistoryWithoutFile > 0 ? $"\n{r.HistoryWithoutFile} history entries were left out because their files are gone." : string.Empty);
				MessageBox.Show(this, text, "Import", MessageBoxButtons.OK, MessageBoxIcon.Information);
			}));
		}

		private void Manager_JobAdded(object sender, DownloadJob job)
		{
			BeginInvokeSafe(() => AddItem(job));
		}

		private void Manager_JobChanged(object sender, DownloadJob job)
		{
			BeginInvokeSafe(() => UpdateItem(job));
		}

		private void Manager_JobRemoved(object sender, DownloadJob job)
		{
			BeginInvokeSafe(() =>
			{
				if (items.TryGetValue(job, out ListViewItem item))
				{
					lvJobs.Items.Remove(item);
					items.Remove(job);
				}
			});
		}

		private static void Manager_JobCompleted(object sender, DownloadJob job)
		{
			MainForm mainForm = Program.MainForm;
			if (job.Status != DownloadStatus.Completed || mainForm == null || mainForm.IsDisposed)
			{
				return;
			}
			try
			{
				mainForm.BeginInvoke(new Action(() =>
				{
					string[] files = job.OutputFiles;
					if (files.Length == 0 || job.Options.Format == OutputFormat.Folder)
					{
						return;
					}
					foreach (string file in files)
					{
						if (WebComicArchives.IsWebComic(file))
						{
							// Updated in the library (or added) so its new pages show
							WebComicArchives.AddToLibrary(file);
						}
						else if (Program.Settings.DownloaderAddToLibrary)
						{
							Program.Scanner.ScanFileOrFolder(file, all: true, removeMissing: false);
						}
					}
					if (Program.Settings.DownloaderOpenWhenDone)
					{
						mainForm.OpenBooks?.Open(files[0], inNewSlot: true);
					}
				}));
			}
			catch (InvalidOperationException)
			{
			}
		}

		private void AddItem(DownloadJob job)
		{
			if (items.ContainsKey(job))
			{
				return;
			}
			ListViewItem item = new ListViewItem(new[] { job.Title, job.Site ?? string.Empty, string.Empty, job.StatusText })
			{
				Tag = job
			};
			items[job] = item;
			lvJobs.Items.Add(item);
		}

		private void UpdateItem(DownloadJob job)
		{
			if (!items.TryGetValue(job, out ListViewItem item))
			{
				return;
			}
			item.SubItems[0].Text = job.Title;
			item.SubItems[1].Text = job.Site ?? string.Empty;
			item.SubItems[3].Text = job.StatusText;
			lvJobs.Invalidate(item.Bounds);
		}

		private void DrawJobSubItem(object sender, DrawListViewSubItemEventArgs e)
		{
			DownloadJob job = e.Item.Tag as DownloadJob;
			if (e.ColumnIndex != 2 || job == null)
			{
				e.DrawDefault = true;
				return;
			}
			e.DrawBackground();
			if (e.Item.Selected)
			{
				e.Graphics.FillRectangle(SystemBrushes.Highlight, e.Bounds);
			}
			Rectangle bar = Rectangle.Inflate(e.Bounds, -4, -4);
			Color accent;
			switch (job.Status)
			{
				case DownloadStatus.Failed:
					accent = Color.IndianRed;
					break;
				case DownloadStatus.Canceled:
					accent = Color.Gray;
					break;
				case DownloadStatus.Completed:
					accent = Color.SeaGreen;
					break;
				default:
					accent = Color.FromArgb(52, 132, 228);
					break;
			}
			using (SolidBrush back = new SolidBrush(Color.FromArgb(40, accent)))
			using (SolidBrush fill = new SolidBrush(accent))
			{
				e.Graphics.FillRectangle(back, bar);
				e.Graphics.FillRectangle(fill, new Rectangle(bar.X, bar.Y, (int)(bar.Width * job.Progress), bar.Height));
			}
			TextRenderer.DrawText(e.Graphics, $"{job.Progress:P0}", lvJobs.Font, bar, e.Item.Selected ? SystemColors.HighlightText : lvJobs.ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
		}

		private void FillLastColumn()
		{
			int others = lvJobs.Columns.Cast<ColumnHeader>().Take(lvJobs.Columns.Count - 1).Sum(c => c.Width);
			int width = lvJobs.ClientSize.Width - others;
			if (width > 120)
			{
				lvJobs.Columns[lvJobs.Columns.Count - 1].Width = width;
			}
		}

		private IEnumerable<DownloadJob> SelectedJobs()
		{
			return lvJobs.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<DownloadJob>();
		}

		private void UpdateLog()
		{
			DownloadJob job = SelectedJobs().FirstOrDefault();
			bool needsBrowser = job != null && job.NeedsBrowser;
			if (browserBar.Visible != needsBrowser)
			{
				browserBar.Visible = needsBrowser;
			}
			string text = job == null ? string.Empty : $"{job.Url}{Environment.NewLine}{job.Log}";
			if (txtLog.Text != text)
			{
				txtLog.Text = text;
				txtLog.SelectionStart = txtLog.TextLength;
				txtLog.ScrollToCaret();
			}
		}

		private void OpenSelected()
		{
			string file = SelectedJobs().SelectMany(j => j.OutputFiles).FirstOrDefault();
			if (file == null)
			{
				return;
			}
			if (Directory.Exists(file))
			{
				Process.Start(file);
			}
			else
			{
				(Main?.OpenBooks ?? Program.MainForm?.OpenBooks)?.Open(file, inNewSlot: true);
			}
		}

		// Opens the download's page in the default browser, where the ComicRack extension can send it
		private void OpenSelectedInBrowser()
		{
			foreach (string url in SelectedJobs().Select(j => Downloader.Webcomics.Dosage.DosageLinks.PageUrl(MangaDownloaderTool.SplitChapterLink(j.Url, out _))).Distinct().Take(10))
			{
				if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
				{
					try
					{
						Process.Start(uri.AbsoluteUri);
					}
					catch (Exception e)
					{
						MessageBox.Show(this, "Could not open the browser:\n" + e.Message, "Downloads", MessageBoxButtons.OK, MessageBoxIcon.Warning);
						return;
					}
				}
			}
		}

		private void ShowSelectedInFolder()
		{
			string file = SelectedJobs().SelectMany(j => j.OutputFiles).FirstOrDefault();
			if (file != null)
			{
				Process.Start("explorer.exe", "/select,\"" + file + "\"");
			}
		}

		#endregion

		#region Chapters, sites and modules

		// Called on a download thread when a series has several chapters
		private IList<ChapterEntry> SelectChapters(DownloadJob job, GalleryInfo info, IList<ChapterEntry> chapters)
		{
			if (!chkChapters.Checked || IsDisposed)
			{
				// Without the chapter list, chapters downloaded before are skipped
				return chapters.Where(c => c.DownloadedTo == null).ToList();
			}
			IList<ChapterEntry> result = chapters;
			Invoke(new Action(() =>
			{
				using (ChapterSelectionDialog dlg = new ChapterSelectionDialog(info["Title"], chapters))
				{
					result = dlg.ShowDialog(this) == DialogResult.OK ? dlg.SelectedChapters : null;
				}
			}));
			return result;
		}

		private void UpdateSitesLink()
		{
			int count = SupportedSitesDialog.Rows(Manager.Catalog.Sites).Count(r => !r.BrowserOnly);
			lnkSites.Text = $"Supported sites ({count})";
		}

		private void ShowSupportedSites()
		{
			using (SupportedSitesDialog dlg = new SupportedSitesDialog(Manager.Catalog.Sites))
			{
				dlg.ShowDialog(this);
			}
		}

		// Downloads the latest site modules from the HDoujin Downloader repository into the user folder
		private void UpdateModules()
		{
			lnkUpdate.Enabled = false;
			lnkUpdate.Text = "Updating site modules…";
			Task.Run(() =>
			{
				int count = ModuleUpdater.Update(UserModulesFolder);
				Manager.ReloadCatalog();
				_ = Manager.Catalog;
				return $"Updated {count} site modules.";
			}).ContinueWith(t => BeginInvokeSafe(() =>
			{
				lnkUpdate.Enabled = true;
				lnkUpdate.Text = "Update site modules";
				UpdateSitesLink();
				if (t.IsFaulted)
				{
					MessageBox.Show(this, "Could not update the site modules:\n" + t.Exception.GetBaseException().Message, "Downloads", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				}
				else
				{
					MessageBox.Show(this, t.Result, "Downloads", MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
			}));
		}

		#region manga-downloader

		private bool toolBusy;

		private void UpdateToolLink()
		{
			MangaDownloaderTool.ToolFolder = ToolFolder;
			if (toolBusy)
			{
				return;
			}
			string exe = MangaDownloaderTool.FindExecutable();
			string version = MangaDownloaderTool.InstalledVersion;
			lnkTool.Text = exe == null ? "Get manga-downloader (600+ more sites)…" : "manga-downloader" + (version != null && IsOwnCopy(exe) ? " " + version : string.Empty) + "…";
		}

		private static bool IsOwnCopy(string exe)
		{
			return exe != null && exe.StartsWith(ToolFolder, StringComparison.OrdinalIgnoreCase);
		}

		private void ManageTool()
		{
			if (toolBusy)
			{
				return;
			}
			MangaDownloaderTool.ToolFolder = ToolFolder;
			string exe = MangaDownloaderTool.FindExecutable();
			if (exe == null)
			{
				string text = "manga-downloader is a separate, open-source program (by elboletaire, AGPL-3.0 license) that downloads from about 600 sites, "
					+ "including many the site modules here don't support or no longer can (MangaFire, MangaPark and others).\n\n"
					+ "ComicRack uses it for links that no site module can download, and to follow webcomics on those sites. "
					+ "Files are saved in the folder and format chosen on this tab (CB7 and CBT are saved as CBZ).\n\n"
					+ "Sites it can only read through a browser window (Cloudflare checks) are not used; for those, use the browser extension.\n\n"
					+ $"Download the latest Windows version from {MangaDownloaderTool.ProjectUrl}/releases now (about 9 MB)? Its checksum is verified before it is installed into:\n{ToolFolder}";
				if (MessageBox.Show(this, text, "manga-downloader", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)
				{
					InstallTool(null);
				}
				return;
			}
			if (!IsOwnCopy(exe))
			{
				MessageBox.Show(this, "ComicRack uses the manga-downloader installed at:\n" + exe + "\n\nUpdate it the way you installed it.", "manga-downloader", MessageBoxButtons.OK, MessageBoxIcon.Information);
				return;
			}
			string installed = MangaDownloaderTool.InstalledVersion;
			toolBusy = true;
			lnkTool.Text = "Checking for a new manga-downloader…";
			Task.Run(() => MangaDownloaderTool.LatestVersionAsync(System.Threading.CancellationToken.None)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				toolBusy = false;
				UpdateToolLink();
				if (t.IsFaulted)
				{
					MessageBox.Show(this, "Could not check for a new version:\n" + t.Exception.GetBaseException().Message, "manga-downloader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}
				string latest = t.Result;
				if (latest == null || latest == installed)
				{
					DialogResult r = MessageBox.Show(this, $"manga-downloader {installed} is the latest version.\n\nOpen its list of supported sites?", "manga-downloader", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
					if (r == DialogResult.Yes)
					{
						Process.Start(MangaDownloaderTool.ProjectUrl + "#supported-sites");
					}
					return;
				}
				if (MessageBox.Show(this, $"manga-downloader {latest} is available (installed: {installed ?? "unknown"}). Update now?", "manga-downloader", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
				{
					InstallTool(installed);
				}
			}));
		}

		private void InstallTool(string previous)
		{
			toolBusy = true;
			lnkTool.Enabled = false;
			Progress<string> progress = new Progress<string>(s => lnkTool.Text = "manga-downloader: " + s + "…");
			Task.Run(() => MangaDownloaderTool.InstallLatestAsync(progress, System.Threading.CancellationToken.None)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				toolBusy = false;
				lnkTool.Enabled = true;
				UpdateToolLink();
				if (t.IsFaulted)
				{
					MessageBox.Show(this, "Could not install manga-downloader:\n" + t.Exception.GetBaseException().Message, "manga-downloader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				}
				else
				{
					MessageBox.Show(this, $"manga-downloader {t.Result} is installed. Links that no site module supports are now downloaded with it.", "manga-downloader", MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
			}));
		}

		#endregion

		#region comics-downloader

		private bool comicsToolBusy;

		private void UpdateComicsToolLink()
		{
			ComicsDownloaderTool.ToolFolder = ComicsToolFolder;
			if (comicsToolBusy)
			{
				return;
			}
			string exe = ComicsDownloaderTool.FindExecutable();
			string version = ComicsDownloaderTool.InstalledVersion;
			bool own = exe != null && exe.StartsWith(ComicsToolFolder, StringComparison.OrdinalIgnoreCase);
			lnkComicsTool.Text = exe == null ? "Get comics-downloader (comic sites)…" : "comics-downloader" + (version != null && own ? " " + version : string.Empty) + "…";
		}

		private void ManageComicsTool()
		{
			if (comicsToolBusy)
			{
				return;
			}
			ComicsDownloaderTool.ToolFolder = ComicsToolFolder;
			string exe = ComicsDownloaderTool.FindExecutable();
			if (exe == null)
			{
				string text = "comics-downloader is a separate, open-source program (by Girbons, MIT license) that downloads comics and manga from "
					+ "ReadComicOnline, ReadAllComics, ComicExtra, MangaDex, MangaKakalot, Manganato and MangaTown.\n\n"
					+ "ComicRack uses it for links of those sites that no site module can download. "
					+ "Files are saved in the folder chosen on this tab, as CBZ (or PDF when PDF is chosen).\n\n"
					+ $"Download the Windows version from {ComicsDownloaderTool.ProjectUrl}/releases now (about 15 MB)? "
					+ $"The project publishes no checksums, so ComicRack only installs releases whose checksum it knows; it is installed into:\n{ComicsToolFolder}";
				if (MessageBox.Show(this, text, "comics-downloader", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)
				{
					InstallComicsTool(false);
				}
				return;
			}
			if (!exe.StartsWith(ComicsToolFolder, StringComparison.OrdinalIgnoreCase))
			{
				MessageBox.Show(this, "ComicRack uses the comics-downloader installed at:\n" + exe + "\n\nUpdate it the way you installed it.", "comics-downloader", MessageBoxButtons.OK, MessageBoxIcon.Information);
				return;
			}
			string installed = ComicsDownloaderTool.InstalledVersion;
			comicsToolBusy = true;
			lnkComicsTool.Text = "Checking for a new comics-downloader…";
			Task.Run(() => ComicsDownloaderTool.LatestVersionAsync(System.Threading.CancellationToken.None)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				comicsToolBusy = false;
				UpdateComicsToolLink();
				if (t.IsFaulted)
				{
					MessageBox.Show(this, "Could not check for a new version:\n" + t.Exception.GetBaseException().Message, "comics-downloader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}
				string latest = t.Result;
				if (latest == null || latest == installed)
				{
					DialogResult r = MessageBox.Show(this, $"comics-downloader {installed} is the latest version.\n\nOpen its list of supported sites?", "comics-downloader", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
					if (r == DialogResult.Yes)
					{
						Process.Start(ComicsDownloaderTool.ProjectUrl + "#supported-sites");
					}
					return;
				}
				if (MessageBox.Show(this, $"comics-downloader {latest} is available (installed: {installed ?? "unknown"}). Update now?", "comics-downloader", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
				{
					InstallComicsTool(false);
				}
			}));
		}

		private void InstallComicsTool(bool allowUnverified)
		{
			comicsToolBusy = true;
			lnkComicsTool.Enabled = false;
			Progress<string> progress = new Progress<string>(s => lnkComicsTool.Text = "comics-downloader: " + s + "…");
			Task.Run(() => ComicsDownloaderTool.InstallLatestAsync(allowUnverified, progress, System.Threading.CancellationToken.None)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				comicsToolBusy = false;
				lnkComicsTool.Enabled = true;
				UpdateComicsToolLink();
				if (t.IsFaulted && t.Exception.GetBaseException() is ComicsDownloaderTool.UnverifiedReleaseException unverified)
				{
					string text = $"comics-downloader {unverified.Version} is newer than the versions ComicRack knows, and the project publishes no checksums, "
						+ "so ComicRack cannot verify that the download is the file the author released.\n\nInstall it anyway?";
					if (MessageBox.Show(this, text, "comics-downloader", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
					{
						InstallComicsTool(true);
					}
				}
				else if (t.IsFaulted)
				{
					MessageBox.Show(this, "Could not install comics-downloader:\n" + t.Exception.GetBaseException().Message, "comics-downloader", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				}
				else
				{
					MessageBox.Show(this, $"comics-downloader {t.Result} is installed. Links of its sites that no site module supports are now downloaded with it.", "comics-downloader", MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
			}));
		}

		#endregion

		private void ShowKapowarr()
		{
			using (KapowarrDialog dialog = new KapowarrDialog())
			{
				dialog.ShowDialog(this);
			}
		}


		private void ShowBrowserExtensionHelp()
		{
			string text = "The ComicRack extension for Microsoft Edge downloads the comic on the page you're viewing, "
				+ "in Edge, and sends it here to be packed and added to your library.\n\n"
				+ "To install it:\n"
				+ "1. On Edge's Extensions page (opened for you next), turn on \"Developer mode\" in the left pane\n"
				+ "2. Click \"Load unpacked\" and select the extension folder (also opened next)\n"
				+ "3. Click the puzzle-piece button in Edge's toolbar and the eye icon next to \"ComicRack Downloader\" to show it\n\n"
				+ "The icon turns green on pages ComicRack has a site module for. Clicking it on more pages queues them; "
				+ "the queue keeps downloading when you leave or close the tab. It also downloads GoComics strips and "
				+ "GetComics posts (GetComics' own server, Pixeldrain and MediaFire links), which only answer browsers. "
				+ "Downloads use the format and folder chosen on this tab.\n\nOpen Edge's Extensions page and the extension folder now?";
			if (MessageBox.Show(this, text, "Edge extension", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
			{
				return;
			}
			if (Directory.Exists(BrowserExtensionFolder))
			{
				Process.Start("explorer.exe", "\"" + BrowserExtensionFolder + "\"");
			}
			try
			{
				Process.Start(new ProcessStartInfo("msedge.exe", "edge://extensions/") { UseShellExecute = true });
			}
			catch (Exception)
			{
				MessageBox.Show(this, "Microsoft Edge wasn't found. Open edge://extensions in Edge yourself.", "Edge extension", MessageBoxButtons.OK, MessageBoxIcon.Information);
			}
		}

		private static string SafeClipboardText()
		{
			try
			{
				return Clipboard.ContainsText() ? Clipboard.GetText().Trim() : null;
			}
			catch (Exception)
			{
				return null;
			}
		}

		// Like HDoujin's clipboard monitor: copied links of supported sites are queued automatically
		private void CheckClipboard()
		{
			string text = SafeClipboardText();
			if (string.IsNullOrEmpty(text) || text == lastClipboard)
			{
				return;
			}
			lastClipboard = text;
			if (!Uri.TryCreate(text, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
			{
				return;
			}
			if (Manager.Catalog.FindSite(text) == null || Manager.CheckDuplicate(text) != null)
			{
				return;
			}
			Manager.Add(text, CurrentOptions());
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

		private class ChapterSelectionDialog : Form
		{
			private readonly CheckedListBox list = new CheckedListBox();

			private readonly IList<ChapterEntry> chapters;

			public IList<ChapterEntry> SelectedChapters => list.CheckedIndices.Cast<int>().Select(i => chapters[i]).ToList();

			public ChapterSelectionDialog(string title, IList<ChapterEntry> chapters)
			{
				this.chapters = chapters;
				Text = "Select Chapters - " + title;
				StartPosition = FormStartPosition.CenterParent;
				Size = new Size(520, 560);
				MinimizeBox = false;
				ShowInTaskbar = false;
				Padding = new Padding(8);

				list.Dock = DockStyle.Fill;
				list.CheckOnClick = true;
				list.IntegralHeight = false;
				foreach (ChapterEntry c in chapters)
				{
					string name = string.IsNullOrWhiteSpace(c.Title) ? c.Url : c.Title;
					// Chapters downloaded before start unticked
					list.Items.Add(c.DownloadedTo != null ? name + "   (downloaded)" : name, isChecked: c.DownloadedTo == null);
				}
				int downloaded = chapters.Count(c => c.DownloadedTo != null);

				Label info = new Label
				{
					Dock = DockStyle.Top,
					AutoSize = false,
					Height = downloaded > 0 ? 40 : 24,
					Text = $"{chapters.Count} chapters found. Each chapter is saved as its own book."
						+ (downloaded > 0 ? $"\n{downloaded} were downloaded before and are not ticked; tick them to download them again." : string.Empty)
				};
				FlowLayoutPanel buttons = new FlowLayoutPanel
				{
					Dock = DockStyle.Bottom,
					FlowDirection = FlowDirection.RightToLeft,
					AutoSize = true,
					Padding = new Padding(0, 6, 0, 0)
				};
				Button ok = new Button { Text = "Download", DialogResult = DialogResult.OK, AutoSize = true };
				Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
				Button none = new Button { Text = "Select None", AutoSize = true };
				Button all = new Button { Text = "Select All", AutoSize = true };
				Button fresh = new Button { Text = "Select New", AutoSize = true, Visible = downloaded > 0 };
				all.Click += (s, e) => SetAll(true);
				none.Click += (s, e) => SetAll(false);
				fresh.Click += (s, e) =>
				{
					for (int i = 0; i < list.Items.Count; i++)
					{
						list.SetItemChecked(i, chapters[i].DownloadedTo == null);
					}
				};
				buttons.Controls.AddRange(new Control[] { cancel, ok, none, all, fresh });
				AcceptButton = ok;
				CancelButton = cancel;
				Controls.Add(list);
				Controls.Add(info);
				Controls.Add(buttons);
				this.Theme();
			}

			private void SetAll(bool value)
			{
				for (int i = 0; i < list.Items.Count; i++)
				{
					list.SetItemChecked(i, value);
				}
			}
		}

		private class SupportedSitesDialog : Form
		{
			private readonly IReadOnlyList<SiteInfo> sites;

			private readonly ListView list = new ListView();

			private readonly TextBox search = new TextBox();

			public SupportedSitesDialog(IReadOnlyList<SiteInfo> sites)
			{
				this.sites = sites;
				Text = "Supported Sites";
				StartPosition = FormStartPosition.CenterParent;
				Size = new Size(760, 640);
				MinimizeBox = false;
				ShowInTaskbar = false;
				Padding = new Padding(8);

				search.Dock = DockStyle.Top;
				search.TextChanged += (s, e) => Fill();
				list.Dock = DockStyle.Fill;
				list.View = View.Details;
				list.FullRowSelect = true;
				list.Columns.Add("Domain", 200);
				list.Columns.Add("Name / notes", 200);
				list.Columns.Add("Downloaded by", 270);
				list.Columns.Add("18+", 40);
				list.DoubleClick += (s, e) =>
				{
					if (list.SelectedItems.Count > 0)
					{
						try
						{
							Process.Start(((SiteRow)list.SelectedItems[0].Tag).Url);
						}
						catch (Exception)
						{
						}
					}
				};
				Label hint = new Label
				{
					Dock = DockStyle.Bottom,
					Height = 68,
					Text = "Site modules come from the HDoujin Downloader project (MIT license). comics-downloader (Girbons, MIT) and manga-downloader "
						+ "(elboletaire, AGPL-3.0) are separate programs, installed from their links on the Downloads tab; the list shows the sites their "
						+ "projects name. Sites only manga-downloader's browser mode reads are not supported. Other sites are tried with a generic image grabber."
				};
				Controls.Add(list);
				Controls.Add(search);
				Controls.Add(hint);
				Fill();
				this.Theme();
			}

			private void Fill()
			{
				string filter = search.Text.Trim();
				bool Has(string s) => s != null && s.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
				list.BeginUpdate();
				list.Items.Clear();
				foreach (SiteRow row in Rows(sites).Where(r => filter.Length == 0 || Has(r.Domain) || Has(r.Name) || Has(r.By)))
				{
					list.Items.Add(new ListViewItem(new[] { row.Domain, row.Name, row.By, row.Adult ? "yes" : string.Empty }) { Tag = row });
				}
				list.EndUpdate();
				Text = $"Supported Sites ({list.Items.Count})";
			}

			public class SiteRow
			{
				public string Domain;

				public string Name;

				public string Url;

				public bool Adult;

				public string By;

				// Only manga-downloader's browser mode reads it, which ComicRack doesn't use
				public bool BrowserOnly;
			}

			private static string Key(string domain) => domain.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? domain.Substring(4).ToLowerInvariant() : domain.ToLowerInvariant();

			// One row per domain, with what downloads it in the order ComicRack tries them: the site module,
			// then comics-downloader and manga-downloader (also when a module fails)
			public static List<SiteRow> Rows(IReadOnlyList<SiteInfo> sites)
			{
				string comicsTool = ComicsDownloaderTool.IsAvailable ? "comics-downloader" : "comics-downloader (not installed)";
				string mangaTool = MangaDownloaderTool.IsAvailable ? "manga-downloader" : "manga-downloader (not installed)";
				Dictionary<string, (SiteRow Row, List<string> By)> rows = new Dictionary<string, (SiteRow, List<string>)>();
				(SiteRow Row, List<string> By) Get(string domain, string name, bool adult)
				{
					string key = Key(domain);
					if (!rows.TryGetValue(key, out var r))
					{
						r = (new SiteRow { Domain = domain.ToLowerInvariant(), Name = name, Adult = adult, Url = "https://" + domain }, new List<string>());
						rows[key] = r;
					}
					return r;
				}
				foreach (SiteInfo site in sites.Where(s => s.Domain != "*"))
				{
					var r = Get(site.Domain, site.Name, site.Adult);
					if (!r.By.Contains("Site module"))
					{
						r.By.Add("Site module");
					}
					if (ComicsDownloaderTool.Supports("https://" + site.Domain) && !r.By.Contains(comicsTool))
					{
						r.By.Add(comicsTool);
					}
				}
				foreach (SiteInfo site in ComicsDownloaderTool.SupportedSites)
				{
					var r = Get(site.Domain, site.Name, false);
					if (!r.By.Contains(comicsTool))
					{
						r.By.Add(comicsTool);
					}
				}
				foreach (MangaDownloaderSite site in MangaDownloaderSites.All)
				{
					var r = Get(site.Domain, site.Notes, site.Adult);
					r.Row.Url = site.Url;
					r.Row.Adult |= site.Adult;
					if (site.Browser)
					{
						r.Row.BrowserOnly = r.By.Count == 0;
						r.By.Add("manga-downloader browser mode (off)");
					}
					else
					{
						r.By.Add(mangaTool);
					}
				}
				foreach (var r in rows.Values)
				{
					r.Row.By = string.Join(", ", r.By);
				}
				return rows.Values.Select(r => r.Row).OrderBy(r => r.Domain, StringComparer.OrdinalIgnoreCase).ToList();
			}
		}
	}
}
