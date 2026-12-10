using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace cYo.Projects.ComicRack.Viewer
{
	// Registers the Comic Shell Extension (ShellExtension\ComicTooltipExt.dll, by theotocopulitos) for the
	// current user: tooltips with ComicInfo.xml and a preview pane for .cbz and .cbr files in Explorer.
	// Everything goes under HKEY_CURRENT_USER, so no administrator rights are needed and other users
	// are not affected.
	public static class ShellExtension
	{
		private const string TooltipClsid = "{47A5205F-CE05-472C-AD85-DDA97106804E}";

		private const string PreviewClsid = "{A2A00338-5734-425D-B5C3-33C7E16B10A6}";

		private const string InfoTipHandler = "{00021500-0000-0000-C000-000000000046}";

		private const string PreviewHandler = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";

		// prevhost.exe, the surrogate Windows runs preview handlers in
		private const string PrevHostAppId = "{6d2b5079-2f0b-48dd-ab7f-97cec514d30b}";

		private const string Classes = @"Software\Classes\";

		private static readonly string[] Extensions = { ".cbz", ".cbr" };

		public static string DllPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShellExtension", "ComicTooltipExt.dll");

		// The extension is 64-bit; it can only be loaded by a 64-bit Explorer
		public static bool IsAvailable => Environment.Is64BitOperatingSystem && File.Exists(DllPath);

		public static bool IsRegistered
		{
			get
			{
				using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Classes + @"CLSID\" + TooltipClsid + @"\InprocServer32"))
				{
					return string.Equals(key?.GetValue(null) as string, DllPath, StringComparison.OrdinalIgnoreCase);
				}
			}
		}

		// Brings the registration in line with the setting; called at startup and when the setting changes
		public static void Apply(bool enabled)
		{
			try
			{
				if (enabled && IsAvailable)
				{
					if (!IsRegistered)
					{
						Register();
					}
				}
				else if (HasAnyRegistration())
				{
					Unregister();
				}
			}
			catch (Exception)
			{
				// A locked-down registry only means no Explorer integration
			}
		}

		public static void Register()
		{
			string dll = DllPath;
			SetClass(TooltipClsid, "ComicRack Comic Info Tooltip", dll);
			SetClass(PreviewClsid, "ComicRack Comic Preview", dll);
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Classes + @"CLSID\" + PreviewClsid))
			{
				key.SetValue("AppID", PrevHostAppId);
				// Lets the preview read comics anywhere the user can
				key.SetValue("DisableLowILProcessIsolation", 1, RegistryValueKind.DWord);
			}
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers"))
			{
				key.SetValue(PreviewClsid, "ComicRack Comic Preview");
			}
			foreach (string target in HandlerTargets())
			{
				SetDefault(Classes + target + @"\shellex\" + InfoTipHandler, TooltipClsid);
				SetDefault(Classes + target + @"\shellex\" + PreviewHandler, PreviewClsid);
			}
			NotifyExplorer();
		}

		public static void Unregister()
		{
			foreach (string target in HandlerTargets())
			{
				DeleteIfOurs(Classes + target + @"\shellex\" + InfoTipHandler, TooltipClsid);
				DeleteIfOurs(Classes + target + @"\shellex\" + PreviewHandler, PreviewClsid);
			}
			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PreviewHandlers", writable: true))
			{
				key?.DeleteValue(PreviewClsid, throwOnMissingValue: false);
			}
			Registry.CurrentUser.DeleteSubKeyTree(Classes + @"CLSID\" + TooltipClsid, throwOnMissingSubKey: false);
			Registry.CurrentUser.DeleteSubKeyTree(Classes + @"CLSID\" + PreviewClsid, throwOnMissingSubKey: false);
			NotifyExplorer();
		}

		private static bool HasAnyRegistration()
		{
			using (RegistryKey a = Registry.CurrentUser.OpenSubKey(Classes + @"CLSID\" + TooltipClsid))
			using (RegistryKey b = Registry.CurrentUser.OpenSubKey(Classes + @"CLSID\" + PreviewClsid))
			{
				return a != null || b != null;
			}
		}

		// Explorer looks for handlers on the extension, on SystemFileAssociations and on the file type
		// (ProgID) the extension is associated with, which wins over the other two. ComicRack's own file
		// type is included so the handlers work when ComicRack opens comics.
		private static string[] HandlerTargets()
		{
			var targets = new System.Collections.Generic.List<string> { Program.ComicRackTypeId };
			foreach (string ext in Extensions)
			{
				targets.Add(ext);
				targets.Add(@"SystemFileAssociations\" + ext);
				using (RegistryKey key = Registry.ClassesRoot.OpenSubKey(ext))
				{
					if (key?.GetValue(null) is string progId && !string.IsNullOrWhiteSpace(progId) && !targets.Contains(progId))
					{
						targets.Add(progId);
					}
				}
			}
			return targets.ToArray();
		}

		private static void SetClass(string clsid, string name, string dll)
		{
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Classes + @"CLSID\" + clsid))
			{
				key.SetValue(null, name);
			}
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Classes + @"CLSID\" + clsid + @"\InprocServer32"))
			{
				key.SetValue(null, dll);
				key.SetValue("ThreadingModel", "Apartment");
			}
		}

		private static void SetDefault(string path, string value)
		{
			using (RegistryKey key = Registry.CurrentUser.CreateSubKey(path))
			{
				key.SetValue(null, value);
			}
		}

		// Only removes entries that point to ComicRack's handlers, never another program's
		private static void DeleteIfOurs(string path, string clsid)
		{
			bool ours;
			using (RegistryKey key = Registry.CurrentUser.OpenSubKey(path))
			{
				ours = string.Equals(key?.GetValue(null) as string, clsid, StringComparison.OrdinalIgnoreCase);
			}
			if (ours)
			{
				Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
			}
		}

		[DllImport("shell32.dll")]
		private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

		private static void NotifyExplorer()
		{
			const int SHCNE_ASSOCCHANGED = 0x08000000;
			SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
		}
	}
}
