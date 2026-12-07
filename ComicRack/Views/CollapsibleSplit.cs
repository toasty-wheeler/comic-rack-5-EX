using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace cYo.Projects.ComicRack.Viewer.Views
{
	// A section with a clickable header bar that folds its content away
	public class CollapsibleSection : Panel
	{
		private readonly SectionHeader header;

		private readonly Panel body = new Panel { Dock = DockStyle.Fill };

		private bool collapsed;

		public event EventHandler CollapsedChanged;

		public CollapsibleSection(string title)
		{
			header = new SectionHeader(this) { Dock = DockStyle.Top };
			Title = title;
			Controls.Add(body);
			Controls.Add(header);
		}

		public string Title
		{
			get => header.Title;
			set
			{
				header.Title = value;
				header.Invalidate();
			}
		}

		// Extra text after the title, like "3 new"
		public string Badge
		{
			get => header.Badge;
			set
			{
				if (header.Badge != value)
				{
					header.Badge = value;
					header.Invalidate();
				}
			}
		}

		public int HeaderHeight => header.Height;

		public Control.ControlCollection Content => body.Controls;

		public bool Collapsed
		{
			get => collapsed;
			set
			{
				if (collapsed == value)
				{
					return;
				}
				collapsed = value;
				body.Visible = !value;
				header.Invalidate();
				CollapsedChanged?.Invoke(this, EventArgs.Empty);
			}
		}

		private class SectionHeader : Control
		{
			private readonly CollapsibleSection owner;

			private bool hot;

			public string Title;

			public string Badge;

			public SectionHeader(CollapsibleSection owner)
			{
				this.owner = owner;
				SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
				SetStyle(ControlStyles.Selectable, false);
				Cursor = Cursors.Hand;
				UpdateHeight();
			}

			private void UpdateHeight()
			{
				Height = Font.Height + 12;
			}

			protected override void OnFontChanged(EventArgs e)
			{
				base.OnFontChanged(e);
				UpdateHeight();
			}

			protected override void OnMouseEnter(EventArgs e)
			{
				base.OnMouseEnter(e);
				hot = true;
				Invalidate();
			}

			protected override void OnMouseLeave(EventArgs e)
			{
				base.OnMouseLeave(e);
				hot = false;
				Invalidate();
			}

			protected override void OnMouseClick(MouseEventArgs e)
			{
				base.OnMouseClick(e);
				if (e.Button == MouseButtons.Left)
				{
					owner.Collapsed = !owner.Collapsed;
				}
			}

			protected override void OnMouseDoubleClick(MouseEventArgs e)
			{
				// A fast second click toggles again instead of being swallowed as a double click
				base.OnMouseDoubleClick(e);
				if (e.Button == MouseButtons.Left)
				{
					owner.Collapsed = !owner.Collapsed;
				}
			}

			private static Color Blend(Color a, Color b, float amount)
			{
				return Color.FromArgb((int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));
			}

			protected override void OnPaint(PaintEventArgs e)
			{
				Color back = owner.Parent?.BackColor ?? BackColor;
				Color fore = owner.ForeColor;
				Graphics g = e.Graphics;
				g.Clear(Blend(back, fore, hot ? 0.13f : 0.07f));
				using (Pen line = new Pen(Blend(back, fore, 0.2f)))
				{
					g.DrawLine(line, 0, Height - 1, Width, Height - 1);
				}
				// Chevron: pointing down when open, right when folded
				int s = Math.Max(4, Font.Height / 4);
				int cx = 8 + s, cy = Height / 2;
				Point[] arrow = owner.Collapsed
					? new[] { new Point(cx - s / 2, cy - s), new Point(cx + s / 2 + 1, cy), new Point(cx - s / 2, cy + s) }
					: new[] { new Point(cx - s, cy - s / 2), new Point(cx, cy + s / 2 + 1), new Point(cx + s, cy - s / 2) };
				g.SmoothingMode = SmoothingMode.AntiAlias;
				using (Brush b = new SolidBrush(Blend(back, fore, 0.75f)))
				{
					g.FillPolygon(b, arrow);
				}
				g.SmoothingMode = SmoothingMode.None;
				int x = cx + s + 8;
				using (Font bold = new Font(Font, FontStyle.Bold))
				{
					Rectangle rc = new Rectangle(x, 0, Width - x, Height);
					TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
					TextRenderer.DrawText(g, Title, bold, rc, fore, flags);
					if (!string.IsNullOrEmpty(Badge))
					{
						x += TextRenderer.MeasureText(g, Title, bold, rc.Size, flags).Width + 6;
						TextRenderer.DrawText(g, Badge, bold, new Rectangle(x, 0, Math.Max(0, Width - x), Height), Color.FromArgb(70, 140, 235), flags);
					}
				}
			}
		}
	}

	// Two sections stacked over each other, split in half by a movable splitter. Folding one
	// gives its space to the other.
	public class CollapsibleSplit : Control
	{
		private readonly SplitContainer split = new SplitContainer
		{
			Dock = DockStyle.Fill,
			Orientation = Orientation.Horizontal,
			SplitterWidth = 6
		};

		private float ratio = 0.5f;

		private bool applying;

		private int appliedHeight = -1;

		public CollapsibleSection First { get; }

		public CollapsibleSection Second { get; }

		// Share of the height the first section gets while both are open
		public float Ratio
		{
			get => ratio;
			set
			{
				ratio = Math.Max(0.1f, Math.Min(0.9f, float.IsNaN(value) ? 0.5f : value));
				ApplyLayout();
			}
		}

		public event EventHandler LayoutChanged;

		public CollapsibleSplit(string firstTitle, string secondTitle)
		{
			First = new CollapsibleSection(firstTitle) { Dock = DockStyle.Fill };
			Second = new CollapsibleSection(secondTitle) { Dock = DockStyle.Fill };
			split.Panel1.Controls.Add(First);
			split.Panel2.Controls.Add(Second);
			split.Panel1MinSize = First.HeaderHeight;
			split.Panel2MinSize = Second.HeaderHeight;
			Controls.Add(split);
			First.CollapsedChanged += Section_CollapsedChanged;
			Second.CollapsedChanged += Section_CollapsedChanged;
			split.SizeChanged += (s, e) => ApplyLayout();
			split.SplitterMoved += (s, e) =>
			{
				// Resizing also moves the splitter (proportionally); only a drag changes the ratio
				if (applying || First.Collapsed || Second.Collapsed || split.Height != appliedHeight)
				{
					return;
				}
				int room = split.Height - split.SplitterWidth;
				if (room > 0)
				{
					ratio = Math.Max(0.1f, Math.Min(0.9f, (float)split.SplitterDistance / room));
					LayoutChanged?.Invoke(this, EventArgs.Empty);
				}
			};
		}

		private void Section_CollapsedChanged(object sender, EventArgs e)
		{
			ApplyLayout();
			LayoutChanged?.Invoke(this, EventArgs.Empty);
		}

		private void ApplyLayout()
		{
			int header = First.HeaderHeight;
			int room = split.Height - split.SplitterWidth;
			if (room < header * 2)
			{
				return;
			}
			int distance;
			if (First.Collapsed)
			{
				distance = header;
			}
			else if (Second.Collapsed)
			{
				distance = room - Second.HeaderHeight;
			}
			else
			{
				distance = (int)Math.Round(room * ratio);
			}
			distance = Math.Max(split.Panel1MinSize, Math.Min(room - split.Panel2MinSize, distance));
			applying = true;
			try
			{
				split.IsSplitterFixed = First.Collapsed || Second.Collapsed;
				if (split.SplitterDistance != distance)
				{
					split.SplitterDistance = distance;
				}
				appliedHeight = split.Height;
			}
			finally
			{
				applying = false;
			}
		}
	}
}
