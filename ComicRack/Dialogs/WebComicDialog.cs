using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using cYo.Common.Windows.Forms;
using cYo.Common.Windows.Forms.Theme;
using cYo.Common.Xml;
using cYo.Projects.ComicRack.Engine.IO;
using cYo.Projects.ComicRack.Engine.IO.Provider.Readers;
using cYo.Projects.ComicRack.Viewer.Views;

namespace cYo.Projects.ComicRack.Viewer.Dialogs
{
	// "Add Web Comic": paste a comic page or the comic's RSS/Atom feed, and ComicRack works out how to read it,
	// shows the first pages, and writes a .cbw web comic that "Update Web Comics" keeps up to date.
	public class WebComicDialog : FormEx
	{
		private static readonly (WebComicDetector.RecipeMode Mode, string Text)[] modes =
		{
			(WebComicDetector.RecipeMode.FollowNextLinks, "Start at the first page and follow the \"next\" links (whole archive)"),
			(WebComicDetector.RecipeMode.FeedItems, "Read the pages listed in an RSS or Atom feed (only what the feed lists)")
		};

		private readonly TextBox txtUrl = new TextBox();

		private readonly Button btDetect = new Button();

		private readonly TextBox txtName = new TextBox();

		private readonly ComboBox cbMode = new ComboBox();

		private readonly Label lblStart = new Label();

		private readonly TextBox txtStart = new TextBox();

		private readonly TextBox txtImage = new TextBox();

		private readonly Label lblLink = new Label();

		private readonly TextBox txtLink = new TextBox();

		private readonly Button btTest = new Button();

		private readonly ListBox lstPreview = new ListBox();

		private readonly PictureBox picPreview = new PictureBox();

		private readonly TextBox txtFolder = new TextBox();

		private readonly Button btBrowse = new Button();

		private readonly CheckBox chkAddToLibrary = new CheckBox();

		private readonly CheckBox chkOpen = new CheckBox();

		private readonly Label lblStatus = new Label();

		private readonly Button btSave = new Button();

		private readonly Button btCancel = new Button();

		private string webSite;

		private int imageMaximumMatches = int.MaxValue;

		private bool busy;

		// The file that was written, when the dialog closes with OK
		public string SavedFile { get; private set; }

		public WebComicDialog(string url = null)
		{
			Text = "Add Web Comic";
			StartPosition = FormStartPosition.CenterParent;
			ShowInTaskbar = false;
			MinimizeBox = false;
			MaximizeBox = true;
			Size = new Size(900, 640);
			MinimumSize = new Size(700, 520);
			BuildLayout();
			txtUrl.Text = url ?? string.Empty;
			string folder = Program.Settings.DownloaderOutputFolder;
			txtFolder.Text = Path.Combine(string.IsNullOrEmpty(folder) ? DownloaderView.DefaultOutputFolder : folder, "Web Comics");
			chkAddToLibrary.Checked = true;
			chkOpen.Checked = false;
			cbMode.SelectedIndex = 0;
			UpdateState();
			this.Theme();
		}

		public static string Show(IWin32Window owner, string url = null)
		{
			using (WebComicDialog dlg = new WebComicDialog(url))
			{
				return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.SavedFile : null;
			}
		}

		protected override void OnShown(EventArgs e)
		{
			base.OnShown(e);
			if (Uri.TryCreate(txtUrl.Text.Trim(), UriKind.Absolute, out _))
			{
				Detect();
			}
			else
			{
				txtUrl.Focus();
			}
		}

		private void BuildLayout()
		{
			Padding = new Padding(10);
			TableLayoutPanel t = new TableLayoutPanel
			{
				Dock = DockStyle.Fill,
				ColumnCount = 3,
				RowCount = 12
			};
			t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
			t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
			for (int i = 0; i < 12; i++)
			{
				t.RowStyles.Add(new RowStyle(i == 9 ? SizeType.Percent : SizeType.AutoSize, 100f));
			}

			Label intro = new Label
			{
				Text = "Paste the address of a comic page (an older page works best) or of the comic's RSS feed, then press Detect. "
					+ "The web comic shows every page on the site and gets new pages with Update Web Comics.",
				AutoSize = true,
				MaximumSize = new Size(840, 0),
				Margin = new Padding(0, 0, 0, 8)
			};
			t.Controls.Add(intro, 0, 0);
			t.SetColumnSpan(intro, 3);

			t.Controls.Add(MakeLabel("Comic page or feed:"), 0, 1);
			txtUrl.Dock = DockStyle.Fill;
			txtUrl.KeyDown += (s, e) =>
			{
				if (e.KeyCode == Keys.Enter)
				{
					e.SuppressKeyPress = true;
					Detect();
				}
			};
			t.Controls.Add(txtUrl, 1, 1);
			btDetect.Text = "Detect";
			btDetect.AutoSize = true;
			btDetect.Click += (s, e) => Detect();
			t.Controls.Add(btDetect, 2, 1);

			t.Controls.Add(MakeLabel("Name:"), 0, 2);
			txtName.Dock = DockStyle.Fill;
			t.Controls.Add(txtName, 1, 2);
			t.SetColumnSpan(txtName, 2);

			t.Controls.Add(MakeLabel("Read it by:"), 0, 3);
			cbMode.DropDownStyle = ComboBoxStyle.DropDownList;
			cbMode.Dock = DockStyle.Fill;
			cbMode.Items.AddRange(modes.Select(m => (object)m.Text).ToArray());
			cbMode.SelectedIndexChanged += (s, e) => UpdateState();
			t.Controls.Add(cbMode, 1, 3);
			t.SetColumnSpan(cbMode, 2);

			t.Controls.Add(lblStart, 0, 4);
			ConfigureLabel(lblStart);
			txtStart.Dock = DockStyle.Fill;
			t.Controls.Add(txtStart, 1, 4);
			t.SetColumnSpan(txtStart, 2);

			Font mono = new Font(FontFamily.GenericMonospace, 8.25f);
			t.Controls.Add(MakeLabel("Comic image pattern:"), 0, 5);
			txtImage.Dock = DockStyle.Fill;
			txtImage.Font = mono;
			t.Controls.Add(txtImage, 1, 5);
			t.SetColumnSpan(txtImage, 2);

			t.Controls.Add(lblLink, 0, 6);
			ConfigureLabel(lblLink);
			txtLink.Dock = DockStyle.Fill;
			txtLink.Font = mono;
			t.Controls.Add(txtLink, 1, 6);
			t.SetColumnSpan(txtLink, 2);

			Label hint = new Label
			{
				Text = "Patterns are regular expressions; the part named \"link\" is the address. Detect fills them in, and you only need to change them if the preview is wrong.",
				AutoSize = true,
				ForeColor = SystemColors.GrayText,
				MaximumSize = new Size(700, 0),
				Margin = new Padding(3, 0, 3, 6)
			};
			t.Controls.Add(hint, 1, 7);
			t.SetColumnSpan(hint, 2);

			t.Controls.Add(MakeLabel("First pages:"), 0, 8);
			btTest.Text = "Test";
			btTest.AutoSize = true;
			btTest.Click += (s, e) => TestRecipe();
			t.Controls.Add(btTest, 2, 8);

			SplitContainer preview = new SplitContainer
			{
				Dock = DockStyle.Fill,
				Orientation = Orientation.Vertical,
				SplitterWidth = 6
			};
			lstPreview.Dock = DockStyle.Fill;
			lstPreview.IntegralHeight = false;
			lstPreview.SelectedIndexChanged += (s, e) => ShowPreviewImage(lstPreview.SelectedItem as string);
			preview.Panel1.Controls.Add(lstPreview);
			picPreview.Dock = DockStyle.Fill;
			picPreview.SizeMode = PictureBoxSizeMode.Zoom;
			preview.Panel2.Controls.Add(picPreview);
			t.Controls.Add(preview, 0, 9);
			t.SetColumnSpan(preview, 3);

			t.Controls.Add(MakeLabel("Save in:"), 0, 10);
			txtFolder.Dock = DockStyle.Fill;
			t.Controls.Add(txtFolder, 1, 10);
			btBrowse.Text = "Folder…";
			btBrowse.AutoSize = true;
			btBrowse.Click += (s, e) => BrowseFolder();
			t.Controls.Add(btBrowse, 2, 10);

			FlowLayoutPanel bottom = new FlowLayoutPanel
			{
				Dock = DockStyle.Fill,
				AutoSize = true,
				WrapContents = false,
				Margin = new Padding(0, 6, 0, 0)
			};
			chkAddToLibrary.Text = "Add to library";
			chkOpen.Text = "Open it";
			foreach (CheckBox cb in new[] { chkAddToLibrary, chkOpen })
			{
				cb.AutoSize = true;
				cb.Margin = new Padding(3, 6, 12, 3);
				bottom.Controls.Add(cb);
			}
			lblStatus.AutoSize = true;
			lblStatus.Margin = new Padding(12, 6, 3, 3);
			bottom.Controls.Add(lblStatus);
			t.Controls.Add(bottom, 0, 11);
			t.SetColumnSpan(bottom, 2);

			FlowLayoutPanel buttons = new FlowLayoutPanel
			{
				AutoSize = true,
				Anchor = AnchorStyles.Right,
				WrapContents = false,
				Margin = new Padding(0, 6, 0, 0)
			};
			btSave.Text = "Save";
			btSave.AutoSize = true;
			btSave.Click += (s, e) => Save();
			btCancel.Text = "Cancel";
			btCancel.AutoSize = true;
			btCancel.DialogResult = DialogResult.Cancel;
			buttons.Controls.Add(btSave);
			buttons.Controls.Add(btCancel);
			t.Controls.Add(buttons, 2, 11);

			Controls.Add(t);
			AcceptButton = null;
			CancelButton = btCancel;
		}

		private static Label MakeLabel(string text)
		{
			Label l = new Label { Text = text };
			ConfigureLabel(l);
			return l;
		}

		private static void ConfigureLabel(Label l)
		{
			l.AutoSize = true;
			l.Anchor = AnchorStyles.Left;
			l.Margin = new Padding(0, 6, 6, 3);
		}

		private WebComicDetector.RecipeMode Mode => modes[Math.Max(0, cbMode.SelectedIndex)].Mode;

		private void UpdateState()
		{
			bool feed = Mode == WebComicDetector.RecipeMode.FeedItems;
			lblStart.Text = feed ? "Feed address:" : "First page:";
			lblLink.Text = feed ? "Page link in feed:" : "Next link pattern:";
			foreach (Control c in new Control[] { txtUrl, btDetect, txtName, cbMode, txtStart, txtImage, txtLink, btTest, txtFolder, btBrowse, btSave })
			{
				c.Enabled = !busy;
			}
			UseWaitCursor = busy;
		}

		private void SetStatus(string text)
		{
			lblStatus.Text = text ?? string.Empty;
		}

		private void Run<T>(Func<Action<string>, T> work, Action<T> done)
		{
			busy = true;
			UpdateState();
			Action<string> progress = text => BeginInvokeSafe(() => SetStatus(text));
			Task.Run(() => work(progress)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				busy = false;
				UpdateState();
				if (t.IsFaulted)
				{
					Exception e = t.Exception.GetBaseException();
					SetStatus("Didn't work: " + e.Message);
					return;
				}
				done(t.Result);
			}));
		}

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

		private void Detect()
		{
			string url = txtUrl.Text.Trim();
			if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
			{
				SetStatus("Enter the address (http:// or https://) of a comic page or feed.");
				txtUrl.Focus();
				return;
			}
			lstPreview.Items.Clear();
			SetPicture(null);
			Run(progress => new WebComicDetector().Detect(url, progress), recipe =>
			{
				txtName.Text = recipe.Name;
				cbMode.SelectedIndex = Array.FindIndex(modes, m => m.Mode == recipe.Mode);
				txtStart.Text = recipe.StartUrl;
				txtImage.Text = recipe.ImagePattern;
				txtLink.Text = recipe.LinkPattern;
				imageMaximumMatches = recipe.ImageMaximumMatches;
				webSite = recipe.WebSite;
				if (recipe.Notes.Count > 0)
				{
					MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, recipe.Notes), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
				TestRecipe();
			});
		}

		// The recipe as the fields now say, or null (with a message) if a field is missing or wrong
		private WebComicDetector.Recipe CurrentRecipe()
		{
			if (!Uri.TryCreate(txtStart.Text.Trim(), UriKind.Absolute, out _))
			{
				SetStatus(lblStart.Text.TrimEnd(':') + " needs a web address. Press Detect first.");
				return null;
			}
			foreach (TextBox box in new[] { txtImage, txtLink })
			{
				try
				{
					if (box.Text.Trim().Length == 0)
					{
						throw new ArgumentException("it is empty");
					}
					new Regex(box.Text.Trim());
				}
				catch (ArgumentException e)
				{
					SetStatus((box == txtImage ? "Comic image pattern" : lblLink.Text.TrimEnd(':')) + " isn't usable: " + e.Message);
					box.Focus();
					return null;
				}
			}
			return new WebComicDetector.Recipe
			{
				Mode = Mode,
				Name = txtName.Text.Trim().Length > 0 ? txtName.Text.Trim() : "Web Comic",
				StartUrl = txtStart.Text.Trim(),
				ImagePattern = txtImage.Text.Trim(),
				ImageMaximumMatches = imageMaximumMatches,
				LinkPattern = txtLink.Text.Trim(),
				WebSite = webSite ?? txtStart.Text.Trim()
			};
		}

		private void TestRecipe()
		{
			WebComicDetector.Recipe recipe = CurrentRecipe();
			if (recipe == null)
			{
				return;
			}
			lstPreview.Items.Clear();
			SetPicture(null);
			Run(progress =>
			{
				progress("Reading the first pages…");
				return recipe.Preview(6).ToList();
			}, pages =>
			{
				lstPreview.Items.AddRange(pages.Cast<object>().ToArray());
				if (pages.Count == 0)
				{
					SetStatus("No pages were found: check the patterns.");
					return;
				}
				SetStatus(pages.Count == 1 ? "Found 1 page: if the comic has more, the next link pattern isn't working." : $"Found the first {pages.Count} pages: check that they're the comic, then Save.");
				lstPreview.SelectedIndex = 0;
			});
		}

		private void ShowPreviewImage(string url)
		{
			if (string.IsNullOrEmpty(url))
			{
				return;
			}
			Task.Run(() => WebComicProvider.BitmapFromBytes(url, refresh: false)).ContinueWith(t => BeginInvokeSafe(() =>
			{
				if (lstPreview.SelectedItem as string == url)
				{
					SetPicture(t.IsFaulted ? null : t.Result);
				}
				else if (!t.IsFaulted)
				{
					t.Result?.Dispose();
				}
			}));
		}

		private void SetPicture(Image image)
		{
			Image old = picPreview.Image;
			picPreview.Image = image;
			old?.Dispose();
		}

		private void BrowseFolder()
		{
			using (FolderBrowserDialog dlg = new FolderBrowserDialog { SelectedPath = txtFolder.Text, Description = "Folder for the web comic file" })
			{
				if (dlg.ShowDialog(this) == DialogResult.OK)
				{
					txtFolder.Text = dlg.SelectedPath;
				}
			}
		}

		private void Save()
		{
			WebComicDetector.Recipe recipe = CurrentRecipe();
			if (recipe == null)
			{
				return;
			}
			string file;
			try
			{
				string folder = txtFolder.Text.Trim();
				Directory.CreateDirectory(folder);
				string name = string.Concat(recipe.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
				file = Path.Combine(folder, (name.Length > 0 ? name : "Web Comic") + ".cbw");
				if (File.Exists(file) && MessageBox.Show(this, $"{Path.GetFileName(file)} already exists. Replace it?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
				{
					return;
				}
				// Keeps the pages already saved in the file
				cYo.Projects.ComicRack.Engine.IO.WebComicArchive.SaveRecipe(file, recipe.ToWebComic());
			}
			catch (Exception e)
			{
				MessageBox.Show(this, "The web comic couldn't be saved: " + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
				return;
			}
			SavedFile = file;
			// Followed when its feed or chapter list is found, so new episodes are saved in the file
			string url = txtUrl.Text.Trim();
			System.Threading.Tasks.Task.Run(() => WebcomicsView.Monitor.Adopt(file, url, System.Threading.CancellationToken.None));
			if (chkAddToLibrary.Checked)
			{
				Program.Scanner.ScanFileOrFolder(file, all: true, removeMissing: false);
			}
			if (chkOpen.Checked)
			{
				Program.MainForm?.OpenBooks?.Open(file, inNewSlot: true);
			}
			DialogResult = DialogResult.OK;
			Close();
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				SetPicture(null);
			}
			base.Dispose(disposing);
		}
	}
}
