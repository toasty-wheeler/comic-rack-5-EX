using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using cYo.Common;
using cYo.Common.Collections;
using cYo.Common.ComponentModel;
using cYo.Common.Drawing;
using cYo.Common.Net;
using cYo.Common.Text;
using cYo.Common.Xml;
using cYo.Projects.ComicRack.Engine.IO.Cache;
using static System.Net.Mime.MediaTypeNames;

namespace cYo.Projects.ComicRack.Engine.IO.Provider.Readers
{
	[FileFormat("eComic (WebComic)", KnownFileFormats.CBW, ".cbw", EnableUpdate = true, Dynamic = true)]
	public class WebComicProvider : ComicProvider, IDynamicImages
	{
		private readonly List<WebComic.WebComicImage> images = new List<WebComic.WebComicImage>();

		// Per page: the archive entry it is stored in, or null when it is read from the site
		private readonly List<string> storedEntries = new List<string>();

		public override bool IsSlow => true;

		public override ImageProviderCapabilities Capabilities => ImageProviderCapabilities.FastFormatCheck;

		public bool RefreshMode
		{
			get;
			set;
		}

		public WebComicProvider()
		{
			base.DisableNtfs = true;
			base.DisableSidecar = true;
		}

		protected override bool IsSupportedImage(ProviderImageInfo file)
		{
			return true;
		}

		protected override bool OnFastFormatCheck(string source)
		{
			if (!source.EndsWith(".cbw", StringComparison.OrdinalIgnoreCase))
				return false;

			return Load(source) != null;
		}

		public override string CreateHash()
		{
			using (FileStream inputStream = File.OpenRead(base.Source))
			{
				return Base32.ToBase32String(new SHA1Managed().ComputeHash(inputStream));
			}
		}

		protected override void OnParse()
		{
			WebComic webComic = Load(base.Source);
			if (webComic == null)
			{
				return;
			}
			webComic.Variables.Add(new ValuePair<string, string>("ComicFileName", Path.GetFileName(base.Source)));
			webComic.Variables.Add(new ValuePair<string, string>("ComicFilePath", "file://" + Path.GetDirectoryName(base.Source)));
			images.Clear();
			storedEntries.Clear();
			// Pages saved in the archive, merged with the recipe's pages in the recipe's order: a
			// stored page is shown where the site lists it, pages only in the archive (the site
			// dropped them, or they came from a download) where they were stored
			List<WebComicArchive.StoredPage> stored = SafePages(base.Source);
			Dictionary<string, int> storedAt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < stored.Count; i++)
			{
				if (stored[i].Source != null && !storedAt.ContainsKey(stored[i].Source))
				{
					storedAt[stored[i].Source] = i;
				}
			}
			int next = 0;
			bool[] shown = new bool[stored.Count];
			bool AddStoredUpTo(int end)
			{
				for (; next < end; next++)
				{
					if (!shown[next])
					{
						shown[next] = true;
						if (!AddPage(null, stored[next]))
						{
							return false;
						}
					}
				}
				return true;
			}
			try
			{
				if (webComic.ImagesSpecified)
				{
					foreach (WebComic.WebComicImage parsedImage in webComic.GetParsedImages(RefreshMode))
					{
						if (storedAt.TryGetValue(SourceOf(parsedImage), out int at))
						{
							if (shown[at])
							{
								continue;
							}
							if (!AddStoredUpTo(at) || !AddStoredUpTo(at + 1))
							{
								return;
							}
						}
						else if (!AddPage(parsedImage, null))
						{
							return;
						}
					}
				}
			}
			catch (Exception)
			{
				// The site can't be read (offline, changed): the stored pages are still shown
			}
			AddStoredUpTo(stored.Count);
		}

		private bool AddPage(WebComic.WebComicImage live, WebComicArchive.StoredPage stored)
		{
			images.Add(live);
			storedEntries.Add(stored?.Entry);
			string name = stored != null ? Path.GetFileName(stored.Entry) : live.Name;
			return FireIndexReady(new ProviderImageInfo(images.Count - 1, name, 0L));
		}

		// The key a page is stored under: its image URL (all of them for a composed page)
		private static string SourceOf(WebComic.WebComicImage image)
		{
			return string.Join(" ", image.Urls.Select(u => u.Url));
		}

		private static List<WebComicArchive.StoredPage> SafePages(string file)
		{
			try
			{
				return WebComicArchive.Pages(file);
			}
			catch (Exception)
			{
				return new List<WebComicArchive.StoredPage>();
			}
		}

		// A page read from the site is kept in the archive, so the comic stays readable when the
		// site changes or goes away
		private void StorePage(WebComic.WebComicImage image, byte[] data)
		{
			if (data == null || data.Length == 0)
			{
				return;
			}
			try
			{
				WebComicArchive.AddPages(base.Source, new[] { new WebComicArchive.NewPage { Source = SourceOf(image), Data = data } });
			}
			catch (Exception)
			{
			}
		}

		protected override byte[] OnRetrieveSourceByteImage(int index)
		{
			if (storedEntries[index] != null)
			{
				try
				{
					return WebComicArchive.ReadPage(base.Source, storedEntries[index]);
				}
				catch (Exception)
				{
					return null;
				}
			}
			WebComic.WebComicImage webComicImage = images[index];
			byte[] page = RetrieveLivePage(webComicImage);
			StorePage(webComicImage, page);
			return page;
		}

		private byte[] RetrieveLivePage(WebComic.WebComicImage webComicImage)
		{
			if (webComicImage.Compositing.IsEmpty)
			{
				return RetrieveSourceByteImage(webComicImage.Urls[0].Url, RefreshMode);
			}
			WebComic.PageCompositing compositing = webComicImage.Compositing;
			var array = (from uri in webComicImage.Urls
				select new
				{
					Uri = uri,
					Bitmap = BitmapFromBytes(uri.Url, RefreshMode)
				} into bmp
				where bmp.Bitmap != null
				select bmp).ToArray();
			Bitmap bitmap = null;
			try
			{
				if (compositing.PageSize.IsEmpty)
				{
					int num = 0;
					int num2 = 0;
					int num3 = 0;
					int num4 = 0;
					int num5 = 0;
					int num6 = 0;
					while (true)
					{
						if (num6 % compositing.Columns == 0 || num6 >= array.Length)
						{
							num = Math.Max(num, num4);
							num2 += num3;
							num3 = 0;
							num4 = 0;
							num5 = 0;
							if (num6 >= array.Length)
							{
								break;
							}
						}
						Bitmap bitmap2 = array[num6].Bitmap;
						num3 = Math.Max(num3, bitmap2.Height);
						num4 += bitmap2.Width;
						num6++;
						num5++;
					}
					int num7 = (int)(Math.Sqrt(num2 * num2 + num * num) * (double)compositing.BorderWidth / 100.0);
					bitmap = new Bitmap(num + num7 * 2, num2 + num7 * 2);
					using (Graphics graphics = Graphics.FromImage(bitmap))
					{
						graphics.Clear(compositing.BackColor);
						int num8 = num7;
						int num9 = num7;
						num5 = 0;
						num3 = 0;
						var array2 = array;
						foreach (var anon in array2)
						{
							int x = (compositing.RightToLeft ? (num - anon.Bitmap.Width - num8) : num8);
							graphics.DrawImage(anon.Bitmap, x, num9, anon.Bitmap.Width, anon.Bitmap.Height);
							num8 += anon.Bitmap.Width;
							num3 = Math.Max(num3, anon.Bitmap.Height);
							if (++num5 >= compositing.Columns)
							{
								num8 = num7;
								num9 += num3;
								num3 = 0;
								num5 = 0;
							}
						}
					}
				}
				else
				{
					int pageWidth = compositing.PageWidth;
					int pageHeight = compositing.PageHeight;
					int num10 = (int)(Math.Sqrt(pageHeight * pageHeight + pageWidth * pageWidth) * (double)compositing.BorderWidth / 100.0);
					bitmap = new Bitmap(pageWidth + num10 * 2, pageHeight + num10 * 2);
					Rectangle rectangle = array.Select(bmp => new Rectangle(bmp.Uri.Left, bmp.Uri.Top, bmp.Bitmap.Width, bmp.Bitmap.Height)).Aggregate(default(Rectangle), (Rectangle current, Rectangle rb) => (!current.IsEmpty) ? Rectangle.Union(current, rb) : rb);
					int num11 = (bitmap.Width - rectangle.Width) / 2;
					int num12 = (bitmap.Height - rectangle.Height) / 2;
					using (Graphics graphics2 = Graphics.FromImage(bitmap))
					{
						graphics2.Clear(compositing.BackColor);
						var array3 = array;
						foreach (var anon2 in array3)
						{
							int x2 = (compositing.RightToLeft ? (pageWidth - num11 - anon2.Uri.Left - anon2.Bitmap.Width) : (num11 + anon2.Uri.Left));
							int y = num12 + anon2.Uri.Top;
							graphics2.DrawImage(anon2.Bitmap, x2, y, anon2.Bitmap.Width, anon2.Bitmap.Height);
						}
					}
				}
				return bitmap.ImageToBytes(ImageFormat.Jpeg);
			}
			catch (Exception)
			{
				return null;
			}
			finally
			{
				array.Select(bmp => bmp.Bitmap).Dispose();
				bitmap.SafeDispose();
			}
		}

		protected override T OnLoadInfo<T>()
		{
			try
			{
				return Load(base.Source).Info as T;
			}
			catch
			{
				return null;
			}
		}


		protected override bool OnStoreInfo(ComicInfo comicInfo)
		{
			try
			{
				WebComic webComic = Load(base.Source);
				webComic.Info = comicInfo.GetInfo(); // For now just force to be ComicInfo, it would create an error when it's a ComicBook
				WebComicArchive.SaveRecipe(base.Source, webComic);
				return true;
			}
			catch (Exception)
			{
				return false;
			}
		}

		public static Bitmap BitmapFromBytes(string url, bool refresh)
		{
			try
			{
				return BitmapExtensions.BitmapFromBytes(RetrieveSourceByteImage(url, refresh));
			}
			catch (Exception)
			{
				return null;
			}
		}

		public static byte[] RetrieveSourceByteImage(string uri, bool refreshMode)
		{
			try
			{
				byte[] item;
				if (FileCache.Default != null && !refreshMode)
				{
					item = FileCache.Default.GetItem(uri);
					if (item != null)
					{
						return item;
					}
				}
				item = HttpAccess.ReadBinary(uri);
				if (item != null && FileCache.Default != null)
				{
					FileCache.Default.AddItem(uri, item);
				}
				return item;
			}
			catch
			{
				return null;
			}
		}

		private static WebComic Load(string file)
		{
			try
			{
				return WebComicArchive.LoadRecipe(file);
			}
			catch (Exception)
			{
				return null;
			}
		}
	}
}
