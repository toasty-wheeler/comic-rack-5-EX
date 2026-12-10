using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using cYo.Common.Windows.Forms.Theme;
using cYo.Common.Xml;
using cYo.Projects.ComicRack.Viewer.Views;

namespace cYo.Projects.ComicRack.Viewer.Dialogs
{
	// Lists the web comics in ComicRack's catalogue (from dosage) and adds the chosen ones as .cbw web comics
	public class WebComicBrowserDialog : Form
	{
		private readonly WebComicCatalog catalog;

		private readonly TextBox txtSearch = new TextBox();

		private readonly ComboBox cbLanguage = new ComboBox();

		private readonly CheckBox chkEnded = new CheckBox();

		private readonly CheckBox chkAdult = new CheckBox();

		private readonly ListView list = new ListView();

		private readonly TextBox txtFolder = new TextBox();

		private readonly CheckBox chkAddToLibrary = new CheckBox();

		private readonly Label lblStatus = new Label();

		private readonly Button btAdd = new Button();

		private List<WebComicCatalog.Entry> shown = new List<WebComicCatalog.Entry>();

		public WebComicBrowserDialog(WebComicCatalog catalog)
		{
			this.catalog = catalog;
			Text = "Browse Web Comics";
			StartPosition = FormStartPosition.CenterParent;
			Size = new Size(780, 640);
			MinimumSize = new Size(560, 400);
			MinimizeBox = false;
			ShowInTaskbar = false;
			Padding = new Padding(8);

			FlowLayoutPanel filters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
			filters.Controls.Add(new Label { Text = "Search:", AutoSize = true, Margin = new Padding(0, 6, 3, 3) });
			txtSearch.Width = 260;
			txtSearch.TextChanged += (s, e) => Fill();
			filters.Controls.Add(txtSearch);
			filters.Controls.Add(new Label { Text = "Language:", AutoSize = true, Margin = new Padding(12, 6, 3, 3) });
			cbLanguage.DropDownStyle = ComboBoxStyle.DropDownList;
			cbLanguage.Width = 70;
			cbLanguage.Items.Add("All");
			cbLanguage.Items.AddRange(catalog.Comics.Select(c => c.Language ?? "en").Distinct().OrderBy(l => l).Cast<object>().ToArray());
			cbLanguage.SelectedItem = "en";
			cbLanguage.SelectedIndexChanged += (s, e) => Fill();
			filters.Controls.Add(cbLanguage);
			chkEnded.Text = "Show ended comics";
			chkEnded.AutoSize = true;
			chkEnded.Checked = true;
			chkEnded.Margin = new Padding(12, 5, 3, 3);
			chkEnded.CheckedChanged += (s, e) => Fill();
			filters.Controls.Add(chkEnded);
			chkAdult.Text = "Show adult comics";
			chkAdult.AutoSize = true;
			chkAdult.Margin = new Padding(12, 5, 3, 3);
			chkAdult.CheckedChanged += (s, e) => Fill();
			filters.Controls.Add(chkAdult);

			list.Dock = DockStyle.Fill;
			list.View = View.Details;
			list.FullRowSelect = true;
			list.HideSelection = false;
			list.VirtualMode = true;
			list.Columns.Add("Web comic", 300);
			list.Columns.Add("Site", 220);
			list.Columns.Add("Language", 70);
			list.Columns.Add("Status", 120);
			list.RetrieveVirtualItem += (s, e) => e.Item = MakeItem(shown[e.ItemIndex]);
			list.SelectedIndexChanged += (s, e) => UpdateButtons();
			list.DoubleClick += (s, e) => AddSelected();

			TableLayoutPanel bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 4, Padding = new Padding(0, 6, 0, 0) };
			bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
			bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			bottom.Controls.Add(new Label { Text = "Save in:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
			txtFolder.Dock = DockStyle.Fill;
			string folder = Program.Settings.DownloaderOutputFolder;
			txtFolder.Text = Path.Combine(string.IsNullOrEmpty(folder) ? DownloaderView.DefaultOutputFolder : folder, "Web Comics");
			bottom.Controls.Add(txtFolder, 1, 0);
			chkAddToLibrary.Text = "Add to library";
			chkAddToLibrary.AutoSize = true;
			chkAddToLibrary.Checked = true;
			bottom.Controls.Add(chkAddToLibrary, 2, 0);
			lblStatus.AutoSize = true;
			lblStatus.Anchor = AnchorStyles.Left;
			bottom.Controls.Add(lblStatus, 0, 1);
			bottom.SetColumnSpan(lblStatus, 2);
			FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
			Button btClose = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
			btAdd.Text = "Add";
			btAdd.AutoSize = true;
			btAdd.Click += (s, e) => AddSelected();
			Button btSite = new Button { Text = "Visit Site", AutoSize = true };
			btSite.Click += (s, e) => VisitSite();
			buttons.Controls.AddRange(new Control[] { btClose, btAdd, btSite });
			bottom.Controls.Add(buttons, 2, 1);
			bottom.SetColumnSpan(buttons, 2);
			CancelButton = btClose;

			Label credit = new Label
			{
				Dock = DockStyle.Bottom,
				AutoSize = false,
				Height = 34,
				ForeColor = SystemColors.GrayText,
				Text = "Each web comic is read from its site page by page and gets new pages with Update Web Comics. "
					+ "The list and the rules for reading each site come from dosage (github.com/webcomics/dosage, MIT licence)."
			};

			Controls.Add(list);
			Controls.Add(filters);
			Controls.Add(credit);
			Controls.Add(bottom);
			this.Theme();
			Fill();
		}

		private ListViewItem MakeItem(WebComicCatalog.Entry e)
		{
			string status = File.Exists(Path.Combine(txtFolder.Text.Trim(), e.FileName)) ? "Added" : (e.Ended ? "Ended" : string.Empty);
			if (e.Adult)
			{
				status = status.Length > 0 ? status + ", 18+" : "18+";
			}
			return new ListViewItem(new[] { e.DisplayName, e.Site, e.Language ?? "en", status });
		}

		private void Fill()
		{
			string search = txtSearch.Text.Trim();
			string language = cbLanguage.SelectedItem as string;
			shown = catalog.Comics.Where(c =>
					(search.Length == 0 || c.DisplayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 || c.Site.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
					&& (language == null || language == "All" || (c.Language ?? "en") == language)
					&& (chkEnded.Checked || !c.Ended)
					&& (chkAdult.Checked || !c.Adult))
				.OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
			list.SelectedIndices.Clear();
			list.VirtualListSize = shown.Count;
			list.Invalidate();
			UpdateButtons();
		}

		private IEnumerable<WebComicCatalog.Entry> Selected => list.SelectedIndices.Cast<int>().Where(i => i < shown.Count).Select(i => shown[i]);

		private void UpdateButtons()
		{
			int count = Selected.Count();
			btAdd.Enabled = count > 0;
			btAdd.Text = count > 1 ? $"Add {count}" : "Add";
			lblStatus.Text = $"{shown.Count:N0} of {catalog.Comics.Count:N0} web comics";
		}

		private void VisitSite()
		{
			WebComicCatalog.Entry e = Selected.FirstOrDefault();
			if (e != null)
			{
				try
				{
					Process.Start(e.Home ?? e.Url);
				}
				catch (Exception)
				{
				}
			}
		}

		private void AddSelected()
		{
			List<WebComicCatalog.Entry> entries = Selected.ToList();
			if (entries.Count == 0)
			{
				return;
			}
			string folder = txtFolder.Text.Trim();
			List<string> files = new List<string>();
			try
			{
				Directory.CreateDirectory(folder);
				foreach (WebComicCatalog.Entry e in entries)
				{
					string file = Path.Combine(folder, e.FileName);
					var comic = cYo.Projects.ComicRack.Downloader.Webcomics.Dosage.DosageCatalog.Find(e.Name);
					if (comic != null)
					{
						// The same file the comic's downloads go into
						file = WebcomicsView.Monitor.ArchiveForDosage(comic, file);
					}
					else if (!File.Exists(file))
					{
						XmlUtility.Store(file, e.ToWebComic());
					}
					files.Add(file);
				}
			}
			catch (Exception ex)
			{
				MessageBox.Show(this, "The web comic couldn't be saved: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
				return;
			}
			if (chkAddToLibrary.Checked)
			{
				foreach (string file in files)
				{
					Program.Scanner.ScanFileOrFolder(file, all: true, removeMissing: false);
				}
			}
			list.Invalidate();
			lblStatus.Text = files.Count == 1
				? $"Added {Path.GetFileNameWithoutExtension(files[0])}. Its pages are read from the site when you open it."
				: $"Added {files.Count} web comics. Their pages are read from the sites when you open them.";
		}

		public static void Show(IWin32Window owner)
		{
			WebComicCatalog catalog;
			try
			{
				catalog = WebComicCatalog.Load();
			}
			catch (Exception e)
			{
				MessageBox.Show(owner, "The list of web comics couldn't be read: " + e.Message, "Browse Web Comics", MessageBoxButtons.OK, MessageBoxIcon.Error);
				return;
			}
			using (WebComicBrowserDialog dlg = new WebComicBrowserDialog(catalog))
			{
				dlg.ShowDialog(owner);
			}
		}
	}
}
