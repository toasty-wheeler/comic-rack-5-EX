using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using cYo.Common.Windows.Forms.Theme;
using cYo.Projects.ComicRack.Downloader;
using cYo.Projects.ComicRack.Downloader.Webcomics.Dosage;

namespace cYo.Projects.ComicRack.Viewer.Views
{
	// Browses the webcomics of dosage's comic list (https://github.com/webcomics/dosage, MIT):
	// follow them, or download every strip.
	public class DosageListDialog : Form
	{
		private readonly TextBox txtSearch = new TextBox();

		private readonly CheckBox chkAdult = new CheckBox();

		private readonly ListView list = new ListView();

		private readonly Label lblCount = new Label();

		private readonly Button btFollow = new Button();

		private readonly Button btArchive = new Button();

		private List<DosageComic> shown = new List<DosageComic>();

		public IList<DosageComic> SelectedComics => list.SelectedIndices.Cast<int>().Select(i => shown[i]).ToList();

		// Download every strip instead of following
		public bool DownloadArchive { get; private set; }

		public DosageListDialog()
		{
			Text = "Webcomic List";
			StartPosition = FormStartPosition.CenterParent;
			Size = new Size(760, 620);
			MinimumSize = new Size(520, 400);
			MinimizeBox = false;
			ShowInTaskbar = false;
			Padding = new Padding(8);

			TableLayoutPanel top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(0, 0, 0, 6) };
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			top.Controls.Add(new Label { Text = "Search:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 0);
			txtSearch.Dock = DockStyle.Fill;
			txtSearch.Margin = new Padding(3, 4, 3, 3);
			txtSearch.TextChanged += (s, e) => Fill();
			txtSearch.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Down && list.Items.Count > 0)
				{
					e.Handled = true;
					list.Focus();
					list.Items[0].Selected = true;
				}
			};
			top.Controls.Add(txtSearch, 1, 0);
			chkAdult.Text = "Show adult comics";
			chkAdult.AutoSize = true;
			chkAdult.Margin = new Padding(12, 6, 3, 3);
			chkAdult.CheckedChanged += (s, e) => Fill();
			top.Controls.Add(chkAdult, 2, 0);

			list.Dock = DockStyle.Fill;
			list.View = View.Details;
			list.FullRowSelect = true;
			list.HideSelection = false;
			list.MultiSelect = true;
			list.VirtualMode = true;
			list.Columns.Add("Webcomic", 280);
			list.Columns.Add("Site", 160);
			list.Columns.Add("Status", 90);
			list.Columns.Add("Language", 90);
			list.RetrieveVirtualItem += (s, e) => e.Item = MakeItem(shown[e.ItemIndex]);
			list.SelectedIndexChanged += (s, e) => UpdateButtons();
			list.VirtualItemsSelectionRangeChanged += (s, e) => UpdateButtons();
			list.DoubleClick += (s, e) => Finish(archive: false);

			FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
			Button cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
			btFollow.Text = "Follow";
			btFollow.AutoSize = true;
			btFollow.Click += (s, e) => Finish(archive: false);
			btArchive.Text = "Download Whole Archive";
			btArchive.AutoSize = true;
			btArchive.Click += (s, e) => Finish(archive: true);
			Button open = new Button { Text = "Open Site", AutoSize = true };
			open.Click += (s, e) =>
			{
				foreach (DosageComic c in SelectedComics.Take(5))
				{
					try
					{
						Process.Start(c.Url);
					}
					catch (Exception)
					{
					}
				}
			};
			buttons.Controls.Add(cancel);
			buttons.Controls.Add(btFollow);
			buttons.Controls.Add(btArchive);
			buttons.Controls.Add(open);
			lblCount.AutoSize = true;
			lblCount.Margin = new Padding(3, 8, 12, 3);
			lblCount.ForeColor = SystemColors.GrayText;
			buttons.Controls.Add(lblCount);
			CancelButton = cancel;

			Label credit = new Label
			{
				Dock = DockStyle.Bottom,
				AutoSize = false,
				Height = 34,
				ForeColor = SystemColors.GrayText,
				Text = "The list comes from the dosage project (MIT license). Strips are read from each comic's own site, with ComicRack's name "
					+ "as the user agent and following the site's robots.txt rules for it. A whole archive is saved in books of 100 strips."
			};

			Controls.Add(list);
			Controls.Add(top);
			Controls.Add(credit);
			Controls.Add(buttons);
			Fill();
			this.Theme();
		}

		private static ListViewItem MakeItem(DosageComic c)
		{
			string language = string.IsNullOrEmpty(c.Language) ? "English" : UrlUtility.LanguageName(c.Language) ?? c.Language;
			return new ListViewItem(new[] { c.Title + (c.Adult ? " (18+)" : string.Empty), c.Family, c.Ended ? "ended" : string.Empty, language });
		}

		private void Fill()
		{
			shown = DosageCatalog.Search(txtSearch.Text.Trim(), chkAdult.Checked)
				.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
			list.SelectedIndices.Clear();
			list.VirtualListSize = shown.Count;
			list.Invalidate();
			lblCount.Text = shown.Count == 1 ? "1 webcomic" : shown.Count + " webcomics";
			UpdateButtons();
		}

		private void UpdateButtons()
		{
			bool any = list.SelectedIndices.Count > 0;
			btFollow.Enabled = btArchive.Enabled = any;
		}

		private void Finish(bool archive)
		{
			if (list.SelectedIndices.Count == 0)
			{
				return;
			}
			if (archive)
			{
				int n = list.SelectedIndices.Count;
				string text = (n == 1 ? "Download every strip of " + shown[list.SelectedIndices[0]].Title : $"Download every strip of {n} webcomics")
					+ "?\n\nLong-running comics have thousands of strips; ComicRack reads them one page at a time, slowly so it doesn't burden the sites, "
					+ "which can take hours. Canceling keeps the strips read so far.";
				if (MessageBox.Show(this, text, "Webcomics", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
				{
					return;
				}
			}
			DownloadArchive = archive;
			DialogResult = DialogResult.OK;
		}
	}
}
