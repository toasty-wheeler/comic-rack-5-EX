using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using cYo.Common.ComponentModel;
using cYo.Common.Drawing;
using cYo.Common.Threading;
using cYo.Projects.ComicRack.Engine.Database;
using cYo.Projects.ComicRack.Engine.IO.Cache;
using cYo.Projects.ComicRack.Engine.IO.Provider;

namespace cYo.Projects.ComicRack.Engine.IO.Network
{
	// An OPDS 1.2 catalog of the library (https://specs.opds.io/opds-1.2) for reading apps such as
	// Panels, Chunky, KyBook or Moon+ Reader: navigation by series, publisher and reading list, search,
	// file downloads, and OPDS-PSE page streaming (https://github.com/anansi-project/opds-pse) so apps
	// can read a book without downloading it.
	//
	// It's a small HTTP/1.1 server on a plain socket rather than HttpListener, because HttpListener
	// needs administrator rights (a URL reservation) to listen on anything but localhost.
	public class OpdsServer : IDisposable
	{
		public const int DefaultPort = 7630;

		private const int PageSize = 50;

		private const int MaxHeaderBytes = 16 * 1024;

		private const int MaxRequestsPerConnection = 200;

		private const string AtomNs = "http://www.w3.org/2005/Atom";

		private const string OpdsNs = "http://opds-spec.org/2010/catalog";

		private const string DcNs = "http://purl.org/dc/terms/";

		private const string OpenSearchNs = "http://a9.com/-/spec/opensearch/1.1/";

		private const string PseNs = "http://vaemendis.net/opds-pse/ns";

		private const string NavigationType = "application/atom+xml;profile=opds-catalog;kind=navigation";

		private const string AcquisitionType = "application/atom+xml;profile=opds-catalog;kind=acquisition";

		private readonly Func<ComicLibrary> library;

		private readonly ImagePool imagePool;

		private readonly ConcurrentDictionary<string, bool> acceptedCredentials = new ConcurrentDictionary<string, bool>();

		private TcpListener listener;

		private volatile bool running;

		public int Port { get; set; } = DefaultPort;

		public string Title { get; set; } = "ComicRack";

		public string UserName { get; set; }

		// See HashPassword; empty means no password is asked for
		public string PasswordHash { get; set; }

		public bool LocalNetworkOnly { get; set; } = true;

		public bool IsRunning => running;

		public Action<string> Log { get; set; }

		// imagePool is optional: without it pages are read from the files directly
		public OpdsServer(Func<ComicLibrary> library, ImagePool imagePool = null)
		{
			this.library = library;
			this.imagePool = imagePool;
		}

		public void Start()
		{
			Stop();
			acceptedCredentials.Clear();
			TcpListener l = new TcpListener(IPAddress.Any, Port);
			l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, false);
			l.Start(50);
			listener = l;
			running = true;
			ThreadUtility.RunInBackground("OPDS server", () => AcceptLoop(l));
		}

		public void Stop()
		{
			running = false;
			try
			{
				listener?.Stop();
			}
			catch (Exception)
			{
			}
			listener = null;
		}

		public void Dispose()
		{
			Stop();
		}

		#region Passwords

		public static string HashPassword(string password)
		{
			if (string.IsNullOrEmpty(password))
			{
				return null;
			}
			byte[] salt = new byte[16];
			using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
			{
				rng.GetBytes(salt);
			}
			const int iterations = 100000;
			using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256))
			{
				return $"pbkdf2-sha256${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(kdf.GetBytes(32))}";
			}
		}

		public static bool VerifyPassword(string password, string hash)
		{
			string[] parts = (hash ?? string.Empty).Split('$');
			if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out int iterations))
			{
				return false;
			}
			try
			{
				byte[] salt = Convert.FromBase64String(parts[2]);
				byte[] expected = Convert.FromBase64String(parts[3]);
				using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(password ?? string.Empty, salt, iterations, HashAlgorithmName.SHA256))
				{
					byte[] actual = kdf.GetBytes(expected.Length);
					int diff = 0;
					for (int i = 0; i < expected.Length; i++)
					{
						diff |= expected[i] ^ actual[i];
					}
					return diff == 0;
				}
			}
			catch (FormatException)
			{
				return false;
			}
		}

		#endregion

		// The addresses other devices on the network can use, e.g. http://192.168.1.20:7630/opds
		public static IEnumerable<string> GetAddresses(int port)
		{
			List<string> list = new List<string>();
			try
			{
				foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
				{
					if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
					{
						continue;
					}
					foreach (UnicastIPAddressInformation a in ni.GetIPProperties().UnicastAddresses)
					{
						if (a.Address.AddressFamily == AddressFamily.InterNetwork && IsLocalNetwork(a.Address))
						{
							list.Add($"http://{a.Address}:{port}/opds");
						}
					}
				}
			}
			catch (Exception)
			{
			}
			return list.Distinct();
		}

		public static bool IsLocalNetwork(IPAddress address)
		{
			if (address.IsIPv4MappedToIPv6)
			{
				address = address.MapToIPv4();
			}
			if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
			{
				return true;
			}
			byte[] b = address.GetAddressBytes();
			if (b.Length == 4)
			{
				return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
					|| (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
			}
			return b.Length == 16 && (b[0] & 0xfe) == 0xfc;
		}

		#region HTTP

		private class Request
		{
			public string Method;
			public string Path;
			public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			public string BaseUrl;

			public string Get(string key) => Query.TryGetValue(key, out string v) ? v : null;
		}

		private class Response
		{
			public int Status = 200;
			public string ContentType = "text/plain; charset=utf-8";
			public byte[] Body;
			public string FilePath;
			public Dictionary<string, string> Headers = new Dictionary<string, string>();
		}

		private void AcceptLoop(TcpListener l)
		{
			while (running && l == listener)
			{
				TcpClient client;
				try
				{
					client = l.AcceptTcpClient();
				}
				catch (Exception)
				{
					break;
				}
				ThreadPool.QueueUserWorkItem(_ => Serve(client));
			}
		}

		private void Serve(TcpClient client)
		{
			using (client)
			{
				try
				{
					IPAddress remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
					if (LocalNetworkOnly && !IsLocalNetwork(remote))
					{
						return;
					}
					client.ReceiveTimeout = 30000;
					client.SendTimeout = 60000;
					NetworkStream stream = client.GetStream();
					for (int n = 0; n < MaxRequestsPerConnection && running; n++)
					{
						Request request = ReadRequest(stream, (IPEndPoint)client.Client.LocalEndPoint);
						if (request == null)
						{
							return;
						}
						Response response;
						try
						{
							response = Handle(request);
						}
						catch (Exception e)
						{
							Log?.Invoke("OPDS: " + request.Path + ": " + e.Message);
							response = Text(500, "Server error");
						}
						bool keepAlive = !(request.Headers.TryGetValue("Connection", out string c) && c.Equals("close", StringComparison.OrdinalIgnoreCase));
						WriteResponse(stream, request, response, keepAlive);
						if (!keepAlive)
						{
							return;
						}
					}
				}
				catch (IOException)
				{
				}
				catch (SocketException)
				{
				}
				catch (ObjectDisposedException)
				{
				}
			}
		}

		private static Request ReadRequest(Stream stream, IPEndPoint local)
		{
			MemoryStream head = new MemoryStream();
			int matched = 0;
			while (true)
			{
				int b = stream.ReadByte();
				if (b < 0)
				{
					return null;
				}
				head.WriteByte((byte)b);
				matched = (b == '\r' || b == '\n') ? (b == '\n' && (matched == 1 || matched == 3) ? matched + 1 : (b == '\r' && (matched == 0 || matched == 2) ? matched + 1 : 0)) : 0;
				if (matched == 4)
				{
					break;
				}
				if (head.Length > MaxHeaderBytes)
				{
					return null;
				}
			}
			string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
			string[] first = lines[0].Split(' ');
			if (first.Length < 3)
			{
				return null;
			}
			Request request = new Request { Method = first[0].ToUpperInvariant() };
			string target = first[1];
			int q = target.IndexOf('?');
			request.Path = Uri.UnescapeDataString((q >= 0 ? target.Substring(0, q) : target).Replace('+', ' ')).TrimEnd('/');
			if (q >= 0)
			{
				foreach (string pair in target.Substring(q + 1).Split('&'))
				{
					int eq = pair.IndexOf('=');
					string key = Unescape(eq >= 0 ? pair.Substring(0, eq) : pair);
					request.Query[key] = eq >= 0 ? Unescape(pair.Substring(eq + 1)) : string.Empty;
				}
			}
			for (int i = 1; i < lines.Length; i++)
			{
				int colon = lines[i].IndexOf(':');
				if (colon > 0)
				{
					request.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
				}
			}
			string host = request.Headers.TryGetValue("Host", out string h) && !string.IsNullOrWhiteSpace(h) ? h : $"{local.Address}:{local.Port}";
			request.BaseUrl = "http://" + host;
			return request;
		}

		private static string Unescape(string s)
		{
			try
			{
				return Uri.UnescapeDataString(s.Replace('+', ' '));
			}
			catch (UriFormatException)
			{
				return s;
			}
		}

		private static void WriteResponse(Stream stream, Request request, Response response, bool keepAlive)
		{
			long length;
			long start = 0;
			FileStream file = null;
			try
			{
				if (response.FilePath != null)
				{
					file = new FileStream(response.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					length = file.Length;
					response.Headers["Accept-Ranges"] = "bytes";
					// a single byte range, so interrupted downloads can resume
					if (request.Headers.TryGetValue("Range", out string range) && TryParseRange(range, file.Length, out long from, out long to))
					{
						response.Status = 206;
						start = from;
						length = to - from + 1;
						response.Headers["Content-Range"] = $"bytes {from}-{to}/{file.Length}";
					}
				}
				else
				{
					length = response.Body?.Length ?? 0;
				}
				StringBuilder sb = new StringBuilder();
				sb.Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(StatusText(response.Status)).Append("\r\n");
				sb.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
				sb.Append("Content-Length: ").Append(length).Append("\r\n");
				sb.Append("Connection: ").Append(keepAlive ? "keep-alive" : "close").Append("\r\n");
				sb.Append("Server: ComicRack-OPDS\r\n");
				foreach (KeyValuePair<string, string> header in response.Headers)
				{
					sb.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
				}
				sb.Append("\r\n");
				byte[] headBytes = Encoding.UTF8.GetBytes(sb.ToString());
				stream.Write(headBytes, 0, headBytes.Length);
				if (request.Method == "HEAD")
				{
					return;
				}
				if (file != null)
				{
					file.Position = start;
					byte[] buffer = new byte[81920];
					long left = length;
					while (left > 0)
					{
						int read = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
						if (read <= 0)
						{
							break;
						}
						stream.Write(buffer, 0, read);
						left -= read;
					}
				}
				else if (response.Body != null)
				{
					stream.Write(response.Body, 0, response.Body.Length);
				}
				stream.Flush();
			}
			finally
			{
				file?.Dispose();
			}
		}

		private static bool TryParseRange(string header, long size, out long from, out long to)
		{
			from = 0;
			to = size - 1;
			if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(",") || size == 0)
			{
				return false;
			}
			string[] parts = header.Substring(6).Split('-');
			if (parts.Length != 2)
			{
				return false;
			}
			if (parts[0].Length == 0)
			{
				if (!long.TryParse(parts[1], out long suffix) || suffix <= 0)
				{
					return false;
				}
				from = Math.Max(0, size - suffix);
				return true;
			}
			if (!long.TryParse(parts[0], out from) || from >= size)
			{
				return false;
			}
			if (parts[1].Length > 0 && long.TryParse(parts[1], out long end))
			{
				to = Math.Min(end, size - 1);
			}
			return to >= from;
		}

		private static string StatusText(int status)
		{
			switch (status)
			{
				case 200: return "OK";
				case 206: return "Partial Content";
				case 302: return "Found";
				case 401: return "Unauthorized";
				case 403: return "Forbidden";
				case 404: return "Not Found";
				case 405: return "Method Not Allowed";
				default: return "Internal Server Error";
			}
		}

		private static Response Text(int status, string text) => new Response { Status = status, Body = Encoding.UTF8.GetBytes(text) };

		private bool Authorized(Request request)
		{
			if (string.IsNullOrEmpty(PasswordHash))
			{
				return true;
			}
			if (!request.Headers.TryGetValue("Authorization", out string auth) || !auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			// the key derivation is slow on purpose; remember credentials that worked so the many
			// thumbnail requests of a feed don't each pay for it
			string token = auth.Substring(6).Trim();
			if (acceptedCredentials.ContainsKey(token))
			{
				return true;
			}
			string decoded;
			try
			{
				decoded = Encoding.UTF8.GetString(Convert.FromBase64String(token));
			}
			catch (FormatException)
			{
				return false;
			}
			int colon = decoded.IndexOf(':');
			if (colon < 0)
			{
				return false;
			}
			string user = decoded.Substring(0, colon);
			string password = decoded.Substring(colon + 1);
			bool ok = (string.IsNullOrEmpty(UserName) || string.Equals(user, UserName, StringComparison.OrdinalIgnoreCase)) && VerifyPassword(password, PasswordHash);
			if (ok)
			{
				acceptedCredentials[token] = true;
			}
			else
			{
				Thread.Sleep(500);
			}
			return ok;
		}

		#endregion

		#region Routing

		private Response Handle(Request request)
		{
			if (request.Method != "GET" && request.Method != "HEAD")
			{
				return Text(405, "Method not allowed");
			}
			if (!Authorized(request))
			{
				Response r = Text(401, "Sign in with the user name and password set in ComicRack's preferences.");
				r.Headers["WWW-Authenticate"] = "Basic realm=\"ComicRack\", charset=\"UTF-8\"";
				return r;
			}
			string path = request.Path;
			if (path == string.Empty)
			{
				return new Response { Status = 302, Headers = { ["Location"] = "/opds" } };
			}
			string[] parts = path.TrimStart('/').Split('/');
			if (parts[0] != "opds")
			{
				return Text(404, "Not found");
			}
			ComicLibrary lib = library();
			if (lib == null)
			{
				return Text(500, "The library isn't open");
			}
			string section = parts.Length > 1 ? parts[1] : string.Empty;
			string arg = parts.Length > 2 ? string.Join("/", parts.Skip(2)) : null;
			switch (section)
			{
				case "":
					return RootFeed(request);
				case "opensearch.xml":
					return OpenSearchDescription(request);
				case "all":
					return BookFeed(request, "all", "All Comics", SortBooks(Books(lib)));
				case "recent":
					return BookFeed(request, "recent", "Recently Added", Books(lib).OrderByDescending(b => b.AddedTime).Take(500).ToList());
				case "reading":
					return BookFeed(request, "reading", "Continue Reading", Books(lib).Where(b => b.OpenedCount > 0 && !b.HasBeenRead).OrderByDescending(b => b.OpenedTime).ToList());
				case "search":
					return Search(request, lib);
				case "series":
					return arg == null ? GroupFeed(request, "series", "Series", Books(lib), b => b.ShadowSeries)
						: BookFeed(request, "series/" + Uri.EscapeDataString(arg), arg, SortBooks(Books(lib).Where(b => GroupKey(b.ShadowSeries) == arg)));
				case "publishers":
					return arg == null ? GroupFeed(request, "publishers", "Publishers", Books(lib), b => b.Publisher)
						: BookFeed(request, "publishers/" + Uri.EscapeDataString(arg), arg, SortBooks(Books(lib).Where(b => GroupKey(b.Publisher) == arg)));
				case "lists":
					return ListFeed(request, lib, arg);
				case "book":
					return BookResource(request, lib, parts);
				default:
					return Text(404, "Not found");
			}
		}

		// Books with something to read: a file, or a web comic
		private static List<ComicBook> Books(ComicLibrary lib)
		{
			return lib.Books.ToArray().Where(b => b.IsLinked).ToList();
		}

		private static List<ComicBook> SortBooks(IEnumerable<ComicBook> books)
		{
			return books.OrderBy(b => b.ShadowSeries ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
				.ThenBy(b => b.ShadowVolume)
				.ThenBy(b => NumberValue(b.ShadowNumber))
				.ThenBy(b => b.ShadowNumber ?? string.Empty, StringComparer.OrdinalIgnoreCase)
				.ThenBy(b => b.ShadowTitle ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
		}

		private static double NumberValue(string number)
		{
			if (string.IsNullOrEmpty(number))
			{
				return double.MaxValue;
			}
			int end = 0;
			while (end < number.Length && (char.IsDigit(number[end]) || number[end] == '.' || (end == 0 && number[end] == '-')))
			{
				end++;
			}
			return double.TryParse(number.Substring(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.MaxValue;
		}

		private const string NoGroup = "(None)";

		private static string GroupKey(string value) => string.IsNullOrWhiteSpace(value) ? NoGroup : value.Trim();

		private Response Search(Request request, ComicLibrary lib)
		{
			string query = (request.Get("q") ?? request.Get("query") ?? string.Empty).Trim();
			string[] words = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			List<ComicBook> found = words.Length == 0 ? new List<ComicBook>() : SortBooks(Books(lib).Where(b =>
			{
				string text = string.Join(" ", b.Caption, b.ShadowSeries, b.ShadowTitle, b.Publisher, b.Writer, b.Characters, b.Teams, b.Tags, b.FileName);
				return words.All(w => text.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0);
			}));
			return BookFeed(request, "search?q=" + Uri.EscapeDataString(query), "Search: " + query, found);
		}

		#endregion

		#region Feeds

		private class Feed : IDisposable
		{
			private readonly MemoryStream stream = new MemoryStream();

			public readonly XmlWriter Writer;

			public readonly string BaseUrl;

			public Feed(string baseUrl, string id, string title, string selfHref, string selfType)
			{
				BaseUrl = baseUrl;
				Writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
				Writer.WriteStartDocument();
				Writer.WriteStartElement("feed", AtomNs);
				Writer.WriteAttributeString("xmlns", "opds", null, OpdsNs);
				Writer.WriteAttributeString("xmlns", "dc", null, DcNs);
				Writer.WriteAttributeString("xmlns", "opensearch", null, OpenSearchNs);
				Writer.WriteAttributeString("xmlns", "pse", null, PseNs);
				Writer.WriteElementString("id", AtomNs, "urn:comicrack:" + id);
				Writer.WriteElementString("title", AtomNs, title);
				Writer.WriteElementString("updated", AtomNs, Timestamp(DateTime.UtcNow));
				Writer.WriteStartElement("author", AtomNs);
				Writer.WriteElementString("name", AtomNs, "ComicRack");
				Writer.WriteEndElement();
				Link("self", selfHref, selfType);
				Link("start", "/opds", NavigationType);
				Link("search", "/opds/opensearch.xml", "application/opensearchdescription+xml");
			}

			public void Link(string rel, string href, string type, string title = null)
			{
				Writer.WriteStartElement("link", AtomNs);
				Writer.WriteAttributeString("rel", rel);
				Writer.WriteAttributeString("href", href);
				Writer.WriteAttributeString("type", type);
				if (title != null)
				{
					Writer.WriteAttributeString("title", title);
				}
				Writer.WriteEndElement();
			}

			public void NavigationEntry(string id, string title, string href, string content, string type = NavigationType)
			{
				Writer.WriteStartElement("entry", AtomNs);
				Writer.WriteElementString("title", AtomNs, title);
				Writer.WriteElementString("id", AtomNs, "urn:comicrack:" + id);
				Writer.WriteElementString("updated", AtomNs, Timestamp(DateTime.UtcNow));
				if (!string.IsNullOrEmpty(content))
				{
					Writer.WriteStartElement("content", AtomNs);
					Writer.WriteAttributeString("type", "text");
					Writer.WriteString(content);
					Writer.WriteEndElement();
				}
				Link("subsection", href, type);
				Writer.WriteEndElement();
			}

			public byte[] Finish()
			{
				Writer.WriteEndElement();
				Writer.WriteEndDocument();
				Writer.Flush();
				return stream.ToArray();
			}

			public void Dispose()
			{
				Writer.Dispose();
			}
		}

		private static string Timestamp(DateTime time)
		{
			if (time == DateTime.MinValue)
			{
				time = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
			}
			return time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
		}

		private static Response Xml(Feed feed, string type) => new Response { ContentType = type + "; charset=utf-8", Body = feed.Finish() };

		private Response RootFeed(Request request)
		{
			using (Feed feed = new Feed(request.BaseUrl, "root", Title, "/opds", NavigationType))
			{
				feed.Link("search", "/opds/search?q={searchTerms}", AcquisitionType);
				feed.NavigationEntry("reading", "Continue Reading", "/opds/reading", "Books you've started", AcquisitionType);
				feed.NavigationEntry("recent", "Recently Added", "/opds/recent", "The newest books in the library", AcquisitionType);
				feed.NavigationEntry("series", "Series", "/opds/series", "Every series");
				feed.NavigationEntry("publishers", "Publishers", "/opds/publishers", "Books by publisher");
				feed.NavigationEntry("lists", "Reading Lists", "/opds/lists", "Your lists and smart lists");
				feed.NavigationEntry("all", "All Comics", "/opds/all", "The whole library, by series", AcquisitionType);
				return Xml(feed, NavigationType);
			}
		}

		private static Response OpenSearchDescription(Request request)
		{
			string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
				+ "<OpenSearchDescription xmlns=\"http://a9.com/-/spec/opensearch/1.1/\">\n"
				+ "  <ShortName>ComicRack</ShortName>\n"
				+ "  <Description>Search the ComicRack library</Description>\n"
				+ "  <InputEncoding>UTF-8</InputEncoding>\n"
				+ "  <OutputEncoding>UTF-8</OutputEncoding>\n"
				+ "  <Url type=\"" + AcquisitionType + "\" template=\"" + SecurityElementEscape(request.BaseUrl) + "/opds/search?q={searchTerms}\"/>\n"
				+ "</OpenSearchDescription>\n";
			return new Response { ContentType = "application/opensearchdescription+xml; charset=utf-8", Body = Encoding.UTF8.GetBytes(xml) };
		}

		private static string SecurityElementEscape(string s) => System.Security.SecurityElement.Escape(s);

		private static int PageNumber(Request request) => int.TryParse(request.Get("page"), out int p) && p > 0 ? p : 1;

		private static string PagedHref(string href, int page) => page <= 1 ? href : href + (href.Contains("?") ? "&" : "?") + "page=" + page;

		private void Paging(Feed feed, string href, string type, int page, int total)
		{
			int pages = Math.Max(1, (total + PageSize - 1) / PageSize);
			feed.Writer.WriteElementString("opensearch", "totalResults", OpenSearchNs, total.ToString(CultureInfo.InvariantCulture));
			feed.Writer.WriteElementString("opensearch", "itemsPerPage", OpenSearchNs, PageSize.ToString(CultureInfo.InvariantCulture));
			feed.Writer.WriteElementString("opensearch", "startIndex", OpenSearchNs, ((page - 1) * PageSize + 1).ToString(CultureInfo.InvariantCulture));
			if (pages > 1)
			{
				feed.Link("first", PagedHref(href, 1), type);
				feed.Link("last", PagedHref(href, pages), type);
			}
			if (page > 1)
			{
				feed.Link("previous", PagedHref(href, page - 1), type);
			}
			if (page < pages)
			{
				feed.Link("next", PagedHref(href, page + 1), type);
			}
		}

		private Response GroupFeed(Request request, string id, string title, List<ComicBook> books, Func<ComicBook, string> key)
		{
			var groups = books.GroupBy(b => GroupKey(key(b)), StringComparer.CurrentCultureIgnoreCase)
				.Select(g => new { Name = g.Key, Count = g.Count() })
				.OrderBy(g => g.Name == NoGroup ? 1 : 0).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
			int page = PageNumber(request);
			string href = "/opds/" + id;
			using (Feed feed = new Feed(request.BaseUrl, id + ":" + page, title, PagedHref(href, page), NavigationType))
			{
				Paging(feed, href, NavigationType, page, groups.Count);
				foreach (var g in groups.Skip((page - 1) * PageSize).Take(PageSize))
				{
					feed.NavigationEntry(id + ":" + g.Name, g.Name, href + "/" + Uri.EscapeDataString(g.Name), g.Count == 1 ? "1 book" : g.Count + " books", AcquisitionType);
				}
				return Xml(feed, NavigationType);
			}
		}

		private Response ListFeed(Request request, ComicLibrary lib, string arg)
		{
			IEnumerable<ComicListItem> items;
			string title = "Reading Lists";
			string href = "/opds/lists";
			if (arg == null)
			{
				items = lib.ComicLists;
			}
			else
			{
				if (!Guid.TryParse(arg, out Guid id))
				{
					return Text(404, "Not found");
				}
				ComicListItem list = FindList(lib.ComicLists, id);
				if (list == null)
				{
					return Text(404, "Not found");
				}
				href += "/" + id;
				title = list.Name;
				if (!(list is ComicListItemFolder folder))
				{
					IEnumerable<ComicBook> books = list.GetBooks().Where(b => b.IsLinked);
					// lists of chosen books keep their order; smart lists are sorted like the rest
					return BookFeed(request, "lists/" + id, title, list is ComicIdListItem ? books.ToList() : SortBooks(books));
				}
				items = folder.Items;
			}
			using (Feed feed = new Feed(request.BaseUrl, "lists:" + (arg ?? "root"), title, href, NavigationType))
			{
				foreach (ComicListItem item in items.ToArray())
				{
					if (item is ComicLibraryListItem)
					{
						continue;
					}
					bool isFolder = item is ComicListItemFolder;
					feed.NavigationEntry("list:" + item.Id, item.Name, "/opds/lists/" + item.Id, isFolder ? "Folder" : item.Description, isFolder ? NavigationType : AcquisitionType);
				}
				return Xml(feed, NavigationType);
			}
		}

		private static ComicListItem FindList(IEnumerable<ComicListItem> items, Guid id)
		{
			foreach (ComicListItem item in items.ToArray())
			{
				if (item.Id == id)
				{
					return item;
				}
				if (item is ComicListItemFolder folder)
				{
					ComicListItem found = FindList(folder.Items, id);
					if (found != null)
					{
						return found;
					}
				}
			}
			return null;
		}

		private Response BookFeed(Request request, string id, string title, List<ComicBook> books)
		{
			int page = PageNumber(request);
			string href = "/opds/" + id;
			using (Feed feed = new Feed(request.BaseUrl, id + ":" + page, title, PagedHref(href, page), AcquisitionType))
			{
				Paging(feed, href, AcquisitionType, page, books.Count);
				foreach (ComicBook book in books.Skip((page - 1) * PageSize).Take(PageSize))
				{
					BookEntry(feed, book);
				}
				return Xml(feed, AcquisitionType);
			}
		}

		private static void BookEntry(Feed feed, ComicBook book)
		{
			XmlWriter w = feed.Writer;
			string bookHref = "/opds/book/" + book.Id;
			w.WriteStartElement("entry", AtomNs);
			w.WriteElementString("title", AtomNs, book.Caption);
			w.WriteElementString("id", AtomNs, "urn:uuid:" + book.Id);
			w.WriteElementString("updated", AtomNs, Timestamp(book.FileModifiedTime != DateTime.MinValue ? book.FileModifiedTime : book.AddedTime));
			foreach (string writer in (book.Writer ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0))
			{
				w.WriteStartElement("author", AtomNs);
				w.WriteElementString("name", AtomNs, writer);
				w.WriteEndElement();
			}
			if (!string.IsNullOrEmpty(book.Publisher))
			{
				w.WriteElementString("dc", "publisher", DcNs, book.Publisher);
			}
			if (book.ShadowYear > 0)
			{
				w.WriteElementString("dc", "issued", DcNs, book.ShadowYear.ToString(CultureInfo.InvariantCulture));
			}
			if (!string.IsNullOrEmpty(book.LanguageISO))
			{
				w.WriteElementString("dc", "language", DcNs, book.LanguageISO);
			}
			foreach (string genre in (book.Genre ?? string.Empty).Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
			{
				w.WriteStartElement("category", AtomNs);
				w.WriteAttributeString("term", genre);
				w.WriteAttributeString("label", genre);
				w.WriteEndElement();
			}
			if (!string.IsNullOrEmpty(book.Summary))
			{
				w.WriteStartElement("summary", AtomNs);
				w.WriteAttributeString("type", "text");
				w.WriteString(book.Summary);
				w.WriteEndElement();
			}
			feed.Link("http://opds-spec.org/image", bookHref + "/cover", "image/jpeg");
			feed.Link("http://opds-spec.org/image/thumbnail", bookHref + "/thumbnail", "image/jpeg");
			if (!book.IsDynamicSource && File.Exists(book.FilePath))
			{
				w.WriteStartElement("link", AtomNs);
				w.WriteAttributeString("rel", "http://opds-spec.org/acquisition");
				w.WriteAttributeString("href", bookHref + "/file/" + Uri.EscapeDataString(Path.GetFileName(book.FilePath)));
				w.WriteAttributeString("type", MimeType(book.FilePath));
				if (book.FileSize > 0)
				{
					w.WriteAttributeString("length", book.FileSize.ToString(CultureInfo.InvariantCulture));
				}
				w.WriteEndElement();
			}
			int pages = book.PageCount;
			if (pages > 0)
			{
				// OPDS-PSE: the app fills in {pageNumber} (from 0) and {maxWidth}
				w.WriteStartElement("link", AtomNs);
				w.WriteAttributeString("rel", "http://vaemendis.net/opds-pse/stream");
				w.WriteAttributeString("type", "image/jpeg");
				w.WriteAttributeString("href", bookHref + "/page/{pageNumber}?width={maxWidth}");
				w.WriteAttributeString("pse", "count", PseNs, pages.ToString(CultureInfo.InvariantCulture));
				if (book.OpenedCount > 0)
				{
					w.WriteAttributeString("pse", "lastRead", PseNs, Math.Max(0, book.CurrentPage).ToString(CultureInfo.InvariantCulture));
					w.WriteAttributeString("pse", "lastReadDate", PseNs, Timestamp(book.OpenedTime));
				}
				w.WriteEndElement();
			}
			w.WriteEndElement();
		}

		public static string MimeType(string file)
		{
			switch (Path.GetExtension(file ?? string.Empty).ToLowerInvariant())
			{
				case ".cbz": return "application/vnd.comicbook+zip";
				case ".zip": return "application/zip";
				case ".cbr": return "application/vnd.comicbook-rar";
				case ".rar": return "application/vnd.rar";
				case ".cb7": return "application/x-cb7";
				case ".cbt": return "application/x-cbt";
				case ".pdf": return "application/pdf";
				case ".epub": return "application/epub+zip";
				case ".djvu": return "image/vnd.djvu";
				default: return "application/octet-stream";
			}
		}

		#endregion

		#region Files and images

		private Response BookResource(Request request, ComicLibrary lib, string[] parts)
		{
			if (parts.Length < 4 || !Guid.TryParse(parts[2], out Guid id))
			{
				return Text(404, "Not found");
			}
			ComicBook book = lib.Books[id];
			if (book == null || !book.IsLinked)
			{
				return Text(404, "Not found");
			}
			switch (parts[3])
			{
				case "file":
					if (book.IsDynamicSource || !File.Exists(book.FilePath))
					{
						return Text(404, "The file isn't there");
					}
					Response file = new Response { ContentType = MimeType(book.FilePath), FilePath = book.FilePath };
					file.Headers["Content-Disposition"] = "attachment; filename*=UTF-8''" + Uri.EscapeDataString(Path.GetFileName(book.FilePath));
					return file;
				case "cover":
					return Image(PageBitmap(book, book.FrontCoverPageIndex), 1200);
				case "thumbnail":
					return Image(Thumbnail(book), 400);
				case "page":
					if (parts.Length < 5 || !int.TryParse(parts[4], out int page) || page < 0 || (book.PageCount > 0 && page >= book.PageCount))
					{
						return Text(404, "No such page");
					}
					int width = int.TryParse(request.Get("width"), out int w) && w > 0 ? w : 0;
					return Image(PageBitmap(book, page), width);
				default:
					return Text(404, "Not found");
			}
		}

		private static Response Image(Bitmap bitmap, int maxWidth)
		{
			if (bitmap == null)
			{
				return Text(404, "No image");
			}
			using (bitmap)
			{
				Bitmap scaled = null;
				try
				{
					if (maxWidth > 0 && bitmap.Width > maxWidth)
					{
						scaled = bitmap.Scale(new Size(maxWidth, Math.Max(1, bitmap.Height * maxWidth / bitmap.Width)));
					}
					byte[] jpeg = (scaled ?? bitmap).ImageToJpegBytes(85);
					Response r = new Response { ContentType = "image/jpeg", Body = jpeg };
					r.Headers["Cache-Control"] = "private, max-age=3600";
					return r;
				}
				finally
				{
					scaled?.Dispose();
				}
			}
		}

		// A copy of the page as it is shown in ComicRack (page order and rotation applied)
		private Bitmap PageBitmap(ComicBook book, int page)
		{
			if (imagePool != null)
			{
				try
				{
					using (IItemLock<PageImage> item = imagePool.GetPage(book.GetPageKey(page, BitmapAdjustment.Empty), book))
					{
						if (item?.Item?.Bitmap != null)
						{
							return new Bitmap(item.Item.Bitmap);
						}
					}
				}
				catch (Exception)
				{
				}
			}
			try
			{
				using (IImageProvider provider = book.OpenProvider())
				{
					if (provider == null || provider.Count == 0)
					{
						return null;
					}
					int index = book.TranslatePageToImageIndex(page);
					if (index < 0 || index >= provider.Count)
					{
						index = Math.Max(0, Math.Min(page, provider.Count - 1));
					}
					return provider.GetImage(index);
				}
			}
			catch (Exception)
			{
				return null;
			}
		}

		private Bitmap Thumbnail(ComicBook book)
		{
			if (imagePool != null)
			{
				try
				{
					using (IItemLock<ThumbnailImage> item = imagePool.GetThumbnail(book))
					{
						if (item?.Item?.Bitmap != null)
						{
							return new Bitmap(item.Item.Bitmap);
						}
					}
				}
				catch (Exception)
				{
				}
			}
			return PageBitmap(book, book.FrontCoverPageIndex);
		}

		#endregion
	}
}
