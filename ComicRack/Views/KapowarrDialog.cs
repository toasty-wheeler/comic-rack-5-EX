using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using cYo.Common.Windows.Forms.Theme;
using cYo.Projects.ComicRack.Downloader;
using cYo.Projects.ComicRack.Engine.Database;

namespace cYo.Projects.ComicRack.Viewer.Views
{
	// Front end for the user's own Kapowarr server (https://github.com/Casvt/Kapowarr): its library,
	// adding volumes from ComicVine, searches for issues and the download queue. Kapowarr downloads
	// into its root folders; ComicRack picks the files up by watching those folders.
	public class KapowarrDialog : Form
	{
		private readonly TextBox txtServer = new TextBox();

		private readonly TextBox txtKey = new TextBox();

		private readonly Button btConnect = new Button();

		private readonly Label lblStatus = new Label();

		private readonly TabControl tabs = new TabControl();

		private readonly ListView lvLibrary = new ListView();

		private readonly Button btSearchIssues = new Button();

		private readonly Button btRefresh = new Button();

		private readonly Button btOpen = new Button();

		private readonly Button btWatch = new Button();

		private readonly TextBox txtSearch = new TextBox();

		private readonly Button btFind = new Button();

		private readonly ListView lvResults = new ListView();

		private readonly ComboBox cbRootFolder = new ComboBox();

		private readonly CheckBox chkSearchNow = new CheckBox();

		private readonly Button btAddVolume = new Button();

		private readonly ListView lvQueue = new ListView();

		private readonly System.Windows.Forms.Timer queueTimer = new System.Windows.Forms.Timer { Interval = 3000 };

		private readonly CancellationTokenSource closing = new CancellationTokenSource();

		private KapowarrClient client;

		private List<KapowarrRootFolder> rootFolders = new List<KapowarrRootFolder>();

		private bool busy;

		private bool queueLoading;

		public KapowarrDialog()
		{
			Text = "Kapowarr";
			StartPosition = FormStartPosition.CenterParent;
			Size = new Size(820, 600);
			MinimumSize = new Size(600, 420);
			MinimizeBox = false;
			ShowInTaskbar = false;
			Padding = new Padding(8);
			BuildLayout();
			txtServer.Text = Program.Settings?.KapowarrUrl ?? "http://localhost:" + KapowarrClient.DefaultPort;
			txtKey.Text = Unprotect(Program.Settings?.KapowarrApiKeyProtected) ?? string.Empty;
			UpdateButtons();
			this.Theme();
		}

		#region Layout

		private void BuildLayout()
		{
			TableLayoutPanel top = new TableLayoutPanel
			{
				Dock = DockStyle.Top,
				AutoSize = true,
				ColumnCount = 5,
				RowCount = 2,
				Padding = new Padding(0, 0, 0, 6)
			};
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.Controls.Add(MakeLabel("Server:"), 0, 0);
			txtServer.Dock = DockStyle.Fill;
			txtServer.Margin = new Padding(3, 4, 3, 3);
			top.Controls.Add(txtServer, 1, 0);
			top.Controls.Add(MakeLabel("API key:"), 2, 0);
			txtKey.Dock = DockStyle.Fill;
			txtKey.Margin = new Padding(3, 4, 3, 3);
			txtKey.UseSystemPasswordChar = true;
			top.Controls.Add(txtKey, 3, 0);
			btConnect.Text = "Connect";
			btConnect.AutoSize = true;
			btConnect.Click += async (s, e) => await Connect();
			top.Controls.Add(btConnect, 4, 0);
			lblStatus.AutoSize = true;
			lblStatus.Margin = new Padding(3, 6, 3, 3);
			lblStatus.ForeColor = SystemColors.GrayText;
			lblStatus.Text = "Kapowarr is a comic library manager you run yourself. Enter its address and click Connect (leave the API key empty to log in).";
			top.Controls.Add(lblStatus, 0, 1);
			top.SetColumnSpan(lblStatus, 5);
			foreach (TextBox t in new[] { txtServer, txtKey })
			{
				t.KeyDown += async (s, e) =>
				{
					if (e.KeyCode == Keys.Enter)
					{
						e.SuppressKeyPress = true;
						await Connect();
					}
				};
			}

			// Library
			TabPage library = new TabPage("Library") { Padding = new Padding(6) };
			SetupList(lvLibrary);
			lvLibrary.Columns.Add("Volume", 300);
			lvLibrary.Columns.Add("Year", 60);
			lvLibrary.Columns.Add("Publisher", 150);
			lvLibrary.Columns.Add("Issues", 80);
			lvLibrary.Columns.Add("Monitored", 80);
			lvLibrary.SelectedIndexChanged += (s, e) => UpdateButtons();
			lvLibrary.DoubleClick += (s, e) => OpenSelected();
			FlowLayoutPanel libraryButtons = ButtonRow();
			btSearchIssues.Text = "Search for Issues";
			btSearchIssues.Click += async (s, e) => await RunOnSelected(v => client.SearchVolumeAsync(v.Id, closing.Token), "Kapowarr is searching for the missing issues of");
			btRefresh.Text = "Refresh && Scan";
			btRefresh.Click += async (s, e) => await RunOnSelected(v => client.RefreshVolumeAsync(v.Id, closing.Token), "Kapowarr is refreshing");
			btOpen.Text = "Open in Kapowarr";
			btOpen.Click += (s, e) => OpenSelected();
			btWatch.Text = "Watch Kapowarr's Folders in ComicRack…";
			btWatch.Click += async (s, e) => await WatchRootFolders();
			foreach (Button b in new[] { btSearchIssues, btRefresh, btOpen, btWatch })
			{
				b.AutoSize = true;
				libraryButtons.Controls.Add(b);
			}
			library.Controls.Add(lvLibrary);
			library.Controls.Add(libraryButtons);

			// Add
			TabPage add = new TabPage("Add Volume") { Padding = new Padding(6) };
			TableLayoutPanel searchRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
			searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			searchRow.Controls.Add(MakeLabel("Title or ComicVine link:"), 0, 0);
			txtSearch.Dock = DockStyle.Fill;
			txtSearch.Margin = new Padding(3, 4, 3, 3);
			txtSearch.KeyDown += async (s, e) =>
			{
				if (e.KeyCode == Keys.Enter)
				{
					e.SuppressKeyPress = true;
					await Find();
				}
			};
			searchRow.Controls.Add(txtSearch, 1, 0);
			btFind.Text = "Search ComicVine";
			btFind.AutoSize = true;
			btFind.Click += async (s, e) => await Find();
			searchRow.Controls.Add(btFind, 2, 0);
			SetupList(lvResults);
			lvResults.MultiSelect = false;
			lvResults.Columns.Add("Volume", 300);
			lvResults.Columns.Add("Year", 60);
			lvResults.Columns.Add("Publisher", 150);
			lvResults.Columns.Add("Issues", 60);
			lvResults.Columns.Add("In Library", 80);
			lvResults.SelectedIndexChanged += (s, e) => UpdateButtons();
			lvResults.DoubleClick += async (s, e) => await AddSelected();
			FlowLayoutPanel addButtons = ButtonRow();
			Label lblRoot = MakeLabel("Root folder:");
			lblRoot.Margin = new Padding(3, 8, 3, 3);
			cbRootFolder.DropDownStyle = ComboBoxStyle.DropDownList;
			cbRootFolder.Width = 260;
			cbRootFolder.Margin = new Padding(3, 5, 12, 3);
			chkSearchNow.Text = "Search for its issues now";
			chkSearchNow.Checked = true;
			chkSearchNow.AutoSize = true;
			chkSearchNow.Margin = new Padding(3, 7, 12, 3);
			btAddVolume.Text = "Add to Kapowarr";
			btAddVolume.AutoSize = true;
			btAddVolume.Click += async (s, e) => await AddSelected();
			addButtons.FlowDirection = FlowDirection.LeftToRight;
			addButtons.Controls.Add(lblRoot);
			addButtons.Controls.Add(cbRootFolder);
			addButtons.Controls.Add(chkSearchNow);
			addButtons.Controls.Add(btAddVolume);
			add.Controls.Add(lvResults);
			add.Controls.Add(searchRow);
			add.Controls.Add(addButtons);

			// Queue
			TabPage queue = new TabPage("Queue") { Padding = new Padding(6) };
			SetupList(lvQueue);
			lvQueue.Columns.Add("Download", 330);
			lvQueue.Columns.Add("Status", 100);
			lvQueue.Columns.Add("Progress", 80);
			lvQueue.Columns.Add("Size", 80);
			lvQueue.Columns.Add("Speed", 90);
			lvQueue.Columns.Add("Source", 100);
			queue.Controls.Add(lvQueue);
			queueTimer.Tick += async (s, e) => await LoadQueue();

			tabs.Dock = DockStyle.Fill;
			tabs.TabPages.Add(library);
			tabs.TabPages.Add(add);
			tabs.TabPages.Add(queue);
			tabs.SelectedIndexChanged += async (s, e) =>
			{
				queueTimer.Enabled = client != null && tabs.SelectedIndex == 2;
				if (queueTimer.Enabled)
				{
					await LoadQueue();
				}
			};

			FlowLayoutPanel bottom = ButtonRow();
			bottom.FlowDirection = FlowDirection.RightToLeft;
			Button close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
			bottom.Controls.Add(close);
			LinkLabel about = new LinkLabel { Text = "About Kapowarr", AutoSize = true, Margin = new Padding(3, 8, 12, 3) };
			about.LinkClicked += (s, e) => StartProcess(KapowarrClient.ProjectUrl);
			bottom.Controls.Add(about);
			CancelButton = close;

			Controls.Add(tabs);
			Controls.Add(top);
			Controls.Add(bottom);
		}

		private static Label MakeLabel(string text)
		{
			return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
		}

		private static FlowLayoutPanel ButtonRow()
		{
			return new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 0) };
		}

		private static void SetupList(ListView list)
		{
			list.Dock = DockStyle.Fill;
			list.View = View.Details;
			list.FullRowSelect = true;
			list.HideSelection = false;
			list.MultiSelect = true;
		}

		#endregion

		#region Connection

		private async Task Connect()
		{
			if (busy)
			{
				return;
			}
			KapowarrClient c;
			try
			{
				c = new KapowarrClient(txtServer.Text, txtKey.Text.Trim());
			}
			catch (KapowarrException e)
			{
				ShowError(e.Message);
				return;
			}
			bool connected = await Busy("Connecting to " + c.BaseUrl + "…", async () =>
			{
				if (string.IsNullOrEmpty(c.ApiKey))
				{
					int method = await c.AuthenticationMethodAsync(closing.Token);
					if (method == 0)
					{
						await c.LoginAsync(null, null, closing.Token);
					}
					else if (!AskLogin(method == 2, out string user, out string password))
					{
						return false;
					}
					else
					{
						await c.LoginAsync(user, password, closing.Token);
					}
				}
				else
				{
					await c.CheckAsync(closing.Token);
				}
				return true;
			});
			if (!connected)
			{
				c.Dispose();
				return;
			}
			client?.Dispose();
			client = c;
			txtServer.Text = c.BaseUrl;
			txtKey.Text = c.ApiKey;
			if (Program.Settings != null)
			{
				Program.Settings.KapowarrUrl = c.BaseUrl;
				Program.Settings.KapowarrApiKeyProtected = Protect(c.ApiKey);
			}
			await LoadLibrary();
		}

		private bool AskLogin(bool withUser, out string user, out string password)
		{
			user = password = null;
			using (Form f = new Form
			{
				Text = "Log in to Kapowarr",
				FormBorderStyle = FormBorderStyle.FixedDialog,
				StartPosition = FormStartPosition.CenterParent,
				MinimizeBox = false,
				MaximizeBox = false,
				ShowInTaskbar = false,
				AutoSize = true,
				AutoSizeMode = AutoSizeMode.GrowAndShrink,
				Padding = new Padding(10)
			})
			{
				TableLayoutPanel t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
				TextBox txtUser = new TextBox { Width = 220 };
				TextBox txtPassword = new TextBox { Width = 220, UseSystemPasswordChar = true };
				if (withUser)
				{
					t.Controls.Add(MakeLabel("Username:"), 0, 0);
					t.Controls.Add(txtUser, 1, 0);
				}
				t.Controls.Add(MakeLabel("Password:"), 0, 1);
				t.Controls.Add(txtPassword, 1, 1);
				FlowLayoutPanel b = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
				Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
				Button ok = new Button { Text = "Log In", DialogResult = DialogResult.OK, AutoSize = true };
				b.Controls.Add(cancel);
				b.Controls.Add(ok);
				t.Controls.Add(b, 0, 2);
				t.SetColumnSpan(b, 2);
				f.Controls.Add(t);
				f.AcceptButton = ok;
				f.CancelButton = cancel;
				f.Theme();
				if (f.ShowDialog(this) != DialogResult.OK)
				{
					return false;
				}
				user = txtUser.Text;
				password = txtPassword.Text;
				return true;
			}
		}

		// Runs a request with the dialog marked busy; errors are shown and give default
		private async Task<T> Busy<T>(string status, Func<Task<T>> action)
		{
			busy = true;
			UseWaitCursor = true;
			lblStatus.Text = status;
			UpdateButtons();
			try
			{
				return await action();
			}
			catch (OperationCanceledException)
			{
				return default;
			}
			catch (KapowarrException e)
			{
				ShowError(e.Message);
				return default;
			}
			catch (Exception e)
			{
				ShowError("Kapowarr: " + e.GetBaseException().Message);
				return default;
			}
			finally
			{
				busy = false;
				if (!IsDisposed)
				{
					UseWaitCursor = false;
					UpdateButtons();
				}
			}
		}

		private void ShowError(string message)
		{
			if (IsDisposed)
			{
				return;
			}
			lblStatus.Text = message;
			MessageBox.Show(this, message, "Kapowarr", MessageBoxButtons.OK, MessageBoxIcon.Warning);
		}

		private void UpdateButtons()
		{
			bool on = client != null && !busy;
			btConnect.Enabled = !busy;
			bool selected = lvLibrary.SelectedItems.Count > 0;
			btSearchIssues.Enabled = btRefresh.Enabled = on && selected;
			btOpen.Enabled = client != null && selected;
			btWatch.Enabled = on;
			btFind.Enabled = on;
			btAddVolume.Enabled = on && lvResults.SelectedItems.Count == 1 && (lvResults.SelectedItems[0].Tag as KapowarrSearchResult)?.AlreadyAdded == null && cbRootFolder.SelectedItem != null;
		}

		#endregion

		#region Library

		private async Task LoadLibrary()
		{
			var data = await Busy("Reading Kapowarr's library…", async () =>
			{
				List<KapowarrVolume> volumes = await client.VolumesAsync(closing.Token);
				List<KapowarrRootFolder> folders = await client.RootFoldersAsync(closing.Token);
				return Tuple.Create(volumes, folders);
			});
			if (data == null || IsDisposed)
			{
				return;
			}
			List<KapowarrVolume> list = data.Item1 ?? new List<KapowarrVolume>();
			rootFolders = data.Item2 ?? new List<KapowarrRootFolder>();
			lvLibrary.BeginUpdate();
			lvLibrary.Items.Clear();
			foreach (KapowarrVolume v in list.OrderBy(v => v.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.Year))
			{
				string title = v.Title + (v.VolumeNumber > 1 ? " Vol. " + v.VolumeNumber : string.Empty);
				lvLibrary.Items.Add(new ListViewItem(new[]
				{
					title,
					v.Year?.ToString() ?? string.Empty,
					v.Publisher ?? string.Empty,
					$"{v.IssuesDownloaded} / {v.IssueCount}",
					v.Monitored ? "yes" : "no"
				}) { Tag = v });
			}
			lvLibrary.EndUpdate();
			cbRootFolder.Items.Clear();
			foreach (KapowarrRootFolder f in rootFolders)
			{
				cbRootFolder.Items.Add(new RootFolderItem(f));
			}
			if (cbRootFolder.Items.Count > 0)
			{
				cbRootFolder.SelectedIndex = 0;
			}
			int complete = list.Count(v => v.IssueCount > 0 && v.IssuesDownloaded >= v.IssueCount);
			lblStatus.Text = $"Connected to {client.BaseUrl}: {list.Count} volumes ({complete} complete), {rootFolders.Count} root folder(s). "
				+ (WatchedRootFolders() ? "ComicRack watches its folders." : "Click \"Watch Kapowarr's Folders\" so its downloads appear in your library.");
			UpdateButtons();
		}

		private sealed class RootFolderItem
		{
			public KapowarrRootFolder Folder { get; }

			public RootFolderItem(KapowarrRootFolder folder)
			{
				Folder = folder;
			}

			public override string ToString() => Folder.Folder;
		}

		private List<KapowarrVolume> SelectedVolumes()
		{
			return lvLibrary.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<KapowarrVolume>().ToList();
		}

		private async Task RunOnSelected(Func<KapowarrVolume, Task> action, string done)
		{
			List<KapowarrVolume> list = SelectedVolumes();
			if (list.Count == 0 || client == null)
			{
				return;
			}
			bool ok = await Busy("Sending to Kapowarr…", async () =>
			{
				foreach (KapowarrVolume v in list)
				{
					await action(v);
				}
				return true;
			});
			if (ok)
			{
				lblStatus.Text = done + " " + (list.Count == 1 ? list[0].Title : list.Count + " volumes") + ". Downloads show on the Queue tab.";
			}
		}

		private void OpenSelected()
		{
			if (client == null)
			{
				return;
			}
			foreach (KapowarrVolume v in SelectedVolumes().Take(5))
			{
				StartProcess(client.VolumePage(v.Id));
			}
		}

		private static void StartProcess(string url)
		{
			try
			{
				Process.Start(url);
			}
			catch (Exception)
			{
			}
		}

		#endregion

		#region Watch folders

		private bool WatchedRootFolders()
		{
			if (Program.Database == null || rootFolders.Count == 0)
			{
				return false;
			}
			return rootFolders.All(f => IsWatched(f.Folder));
		}

		private static bool IsWatched(string path)
		{
			string p = path.TrimEnd('\\', '/');
			return Program.Database.WatchFolders.Folders.Any(f => string.Equals(f.TrimEnd('\\', '/'), p, StringComparison.OrdinalIgnoreCase));
		}

		// Kapowarr's root folders become watched library folders. A folder that doesn't exist here
		// (Kapowarr runs on another computer or in Docker) is asked for as a local or network path.
		private async Task WatchRootFolders()
		{
			if (client == null || Program.Database == null)
			{
				return;
			}
			List<KapowarrRootFolder> folders = await Busy("Reading Kapowarr's root folders…", () => client.RootFoldersAsync(closing.Token));
			if (folders == null)
			{
				return;
			}
			rootFolders = folders;
			if (folders.Count == 0)
			{
				ShowError("Kapowarr has no root folder yet (Kapowarr: Settings > Media Management)");
				return;
			}
			List<string> added = new List<string>();
			foreach (KapowarrRootFolder f in folders)
			{
				string path = f.Folder;
				if (!LooksLocal(path) || !Directory.Exists(path))
				{
					path = AskLocalPath(f.Folder);
					if (path == null)
					{
						continue;
					}
				}
				if (!IsWatched(path))
				{
					Program.Database.WatchFolders.Add(new WatchFolder(path, watch: true));
				}
				Program.Scanner.ScanFileOrFolder(path, all: true, removeMissing: false);
				added.Add(path);
			}
			if (added.Count > 0)
			{
				lblStatus.Text = "ComicRack now watches " + string.Join(", ", added) + "; Kapowarr's downloads are added to your library as they arrive.";
			}
		}

		private static bool LooksLocal(string path)
		{
			return !string.IsNullOrEmpty(path) && (path.Length >= 2 && path[1] == ':' || path.StartsWith(@"\\", StringComparison.Ordinal));
		}

		private string AskLocalPath(string serverPath)
		{
			using (FolderBrowserDialog dlg = new FolderBrowserDialog
			{
				Description = $"Kapowarr saves comics in \"{serverPath}\" on its computer. Choose the same folder as this computer sees it (a local or network folder):",
				ShowNewFolderButton = false
			})
			{
				return dlg.ShowDialog(this) == DialogResult.OK ? dlg.SelectedPath : null;
			}
		}

		#endregion

		#region Add

		private async Task Find()
		{
			string query = txtSearch.Text.Trim();
			if (client == null || query.Length == 0)
			{
				return;
			}
			List<KapowarrSearchResult> results = await Busy("Searching ComicVine…", () => client.SearchAsync(query, closing.Token));
			if (results == null || IsDisposed)
			{
				return;
			}
			lvResults.BeginUpdate();
			lvResults.Items.Clear();
			foreach (KapowarrSearchResult r in results)
			{
				string title = r.Title + (r.VolumeNumber > 1 ? " Vol. " + r.VolumeNumber : string.Empty);
				lvResults.Items.Add(new ListViewItem(new[]
				{
					title,
					r.Year?.ToString() ?? string.Empty,
					r.Publisher ?? string.Empty,
					r.IssueCount.ToString(),
					r.AlreadyAdded != null ? "yes" : string.Empty
				}) { Tag = r, ToolTipText = r.Description });
			}
			lvResults.EndUpdate();
			lblStatus.Text = results.Count == 0 ? "ComicVine found nothing for \"" + query + "\"" : $"{results.Count} volumes found. Select one and click Add to Kapowarr.";
			UpdateButtons();
		}

		private async Task AddSelected()
		{
			if (client == null || lvResults.SelectedItems.Count != 1 || !(lvResults.SelectedItems[0].Tag is KapowarrSearchResult r) || r.AlreadyAdded != null)
			{
				return;
			}
			if (!(cbRootFolder.SelectedItem is RootFolderItem root))
			{
				ShowError("Kapowarr has no root folder yet (Kapowarr: Settings > Media Management)");
				return;
			}
			bool search = chkSearchNow.Checked;
			KapowarrVolume v = await Busy("Adding " + r.Title + "…", () => client.AddVolumeAsync(r.ComicVineId, root.Folder.Id, monitor: true, autoSearch: search, closing.Token));
			if (v == null || IsDisposed)
			{
				return;
			}
			r.AlreadyAdded = v.Id;
			lvResults.SelectedItems[0].SubItems[4].Text = "yes";
			await LoadLibrary();
			lblStatus.Text = $"{r.Title} was added to Kapowarr" + (search ? ", which is searching for its issues (see the Queue tab)." : ".");
		}

		#endregion

		#region Queue

		private async Task LoadQueue()
		{
			if (client == null || queueLoading || IsDisposed)
			{
				return;
			}
			queueLoading = true;
			try
			{
				List<KapowarrDownload> list = await client.QueueAsync(closing.Token);
				if (IsDisposed)
				{
					return;
				}
				lvQueue.BeginUpdate();
				lvQueue.Items.Clear();
				foreach (KapowarrDownload d in list ?? new List<KapowarrDownload>())
				{
					lvQueue.Items.Add(new ListViewItem(new[]
					{
						d.Title ?? d.WebTitle ?? string.Empty,
						d.Status ?? string.Empty,
						d.Progress.ToString("0") + "%",
						d.Size > 0 ? FormatBytes(d.Size) : string.Empty,
						d.Speed > 0 ? FormatBytes((long)d.Speed) + "/s" : string.Empty,
						d.SourceName ?? string.Empty
					}) { Tag = d });
				}
				lvQueue.EndUpdate();
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception e)
			{
				queueTimer.Enabled = false;
				lblStatus.Text = "Could not read Kapowarr's queue: " + e.GetBaseException().Message;
			}
			finally
			{
				queueLoading = false;
			}
		}

		private static string FormatBytes(long bytes)
		{
			string[] units = { "B", "KB", "MB", "GB" };
			double v = bytes;
			int u = 0;
			while (v >= 1024 && u < units.Length - 1)
			{
				v /= 1024;
				u++;
			}
			return v.ToString(u == 0 ? "0" : "0.0") + " " + units[u];
		}

		#endregion

		#region API key storage

		// Encrypted for the Windows user, so the settings file doesn't hold the key in clear text
		internal static string Protect(string key)
		{
			if (string.IsNullOrEmpty(key))
			{
				return null;
			}
			try
			{
				return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
			}
			catch (CryptographicException)
			{
				return null;
			}
		}

		internal static string Unprotect(string data)
		{
			if (string.IsNullOrEmpty(data))
			{
				return null;
			}
			try
			{
				return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(data), null, DataProtectionScope.CurrentUser));
			}
			catch (Exception e) when (e is CryptographicException || e is FormatException)
			{
				return null;
			}
		}

		#endregion

		protected override async void OnShown(EventArgs e)
		{
			base.OnShown(e);
			if (!string.IsNullOrEmpty(txtKey.Text) && !string.IsNullOrEmpty(Program.Settings?.KapowarrUrl))
			{
				await Connect();
			}
		}

		protected override void OnFormClosed(FormClosedEventArgs e)
		{
			queueTimer.Stop();
			closing.Cancel();
			client?.Dispose();
			base.OnFormClosed(e);
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				queueTimer.Dispose();
				closing.Dispose();
			}
			base.Dispose(disposing);
		}
	}
}
