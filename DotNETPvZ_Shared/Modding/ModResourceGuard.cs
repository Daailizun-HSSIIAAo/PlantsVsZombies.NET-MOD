// Registration-time resource validation. Kept dependency-free so it also works in tools/tests
// that do not have a GraphicsDevice yet.
using System;
using System.IO;

namespace Lawn.Modding
{
	internal static class ModResourceGuard
	{
		internal const int MaxImageDimension = 2048;

		internal static string ModsRoot
		{
			get
			{
				if (!string.IsNullOrEmpty(ModLoader.ModsDirectory)) return ModLoader.ModsDirectory;
				return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			}
		}

		internal static string ResolveInside(string owner, string folder, string normalized)
		{
			if (string.IsNullOrEmpty(owner) || owner == "." || owner == ".." || owner.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
				throw new ArgumentException("Invalid MOD owner id");
			string root = Path.GetFullPath(Path.Combine(ResolveModDirectory(owner), "art", folder));
			string full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
			if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				throw new ArgumentException("Resource path escapes its MOD folder");
			return full;
		}

		/// <summary>解析 MOD 归属的实际目录：优先 &lt;Mods&gt;/&lt;owner&gt;，并兼容本地化/别名目录（按 mod.json 的 id 匹配，例如 Mods/魔法版 → magic_edition）。</summary>
		internal static string ResolveModDirectory(string owner)
		{
			if (string.IsNullOrEmpty(owner) || owner == "." || owner == ".." || owner.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
				throw new ArgumentException("Invalid MOD owner id");
			string direct = Path.Combine(ModsRoot, owner);
			if (Directory.Exists(direct)) return direct;
			try
			{
				if (Directory.Exists(ModsRoot))
				{
					foreach (string dir in Directory.GetDirectories(ModsRoot))
					{
						string manifest = Path.Combine(dir, "mod.json");
						if (!File.Exists(manifest)) continue;
						try
						{
							string json = File.ReadAllText(manifest);
							int idPos = json.IndexOf("\"id\"", StringComparison.Ordinal);
							if (idPos < 0) continue;
							int colon = json.IndexOf(':', idPos + 4); if (colon < 0) continue;
							int q1 = json.IndexOf('"', colon + 1); if (q1 < 0) continue;
							int q2 = json.IndexOf('"', q1 + 1); if (q2 < 0) continue;
							if (string.Equals(json.Substring(q1 + 1, q2 - q1 - 1).Trim(), owner, StringComparison.OrdinalIgnoreCase)) return dir;
						}
						catch { }
					}
				}
			}
			catch { }
			return direct;
		}

		internal static bool IsImagePath(string normalized)
		{
			string ext = Path.GetExtension(normalized).ToLowerInvariant();
			return ext == ".png" || ext == ".jpg" || ext == ".jpeg";
		}

		// Reads only the header: PNG IHDR, or a JPEG SOF marker. No GDI+/System.Drawing dependency.
		internal static bool TryReadImageSize(string full, out int width, out int height)
		{
			width = height = 0;
			try
			{
				using (FileStream fs = File.OpenRead(full))
				{
					byte[] b = new byte[24];
					if (fs.Read(b, 0, b.Length) < 24) return false;
					if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
						&& b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
					{
						if (b[12] != (byte)'I' || b[13] != (byte)'H' || b[14] != (byte)'D' || b[15] != (byte)'R') return false;
						width = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
						height = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
						return width > 0 && height > 0;
					}
					if (b[0] != 0xFF || b[1] != 0xD8) return false;
					fs.Position = 2;
					while (fs.Position + 1 < fs.Length)
					{
						int prefix = fs.ReadByte();
						if (prefix != 0xFF) continue;
						int marker = fs.ReadByte();
						while (marker == 0xFF) marker = fs.ReadByte();
						if (marker < 0) return false;
						if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
						int hi = fs.ReadByte(), lo = fs.ReadByte();
						if (hi < 0 || lo < 0) return false;
						int length = (hi << 8) | lo;
						if (length < 2 || fs.Position + length - 2 > fs.Length) return false;
						bool sof = (marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7)
							|| (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF);
						if (sof)
						{
							if (length < 7) return false;
							byte[] seg = new byte[5];
							if (fs.Read(seg, 0, 5) != 5) return false;
							height = (seg[1] << 8) | seg[2];
							width = (seg[3] << 8) | seg[4];
							return width > 0 && height > 0;
						}
						if (marker == 0xDA) return false; // Start of scan before any frame header.
						fs.Position += length - 2;
					}
				}
			}
			catch { }
			return false;
		}

		internal static void ValidateImage(string owner, string normalized, int frameWidth, int frameHeight, int frameCount)
		{
			string full = ResolveInside(owner, "images", normalized);
			if (!IsImagePath(normalized))
				throw new ArgumentException("Art format must be .png, .jpg or .jpeg");
			if (!File.Exists(full))
				throw new ArgumentException("Art file not found: " + normalized);
			int width, height;
			if (!TryReadImageSize(full, out width, out height))
				throw new ArgumentException("Art file is not a readable PNG or JPEG: " + normalized);
			if (width > MaxImageDimension || height > MaxImageDimension)
				throw new ArgumentException("Art image exceeds 2048x2048: " + width + "x" + height);
			if (frameWidth > 0)
			{
				if (width % frameWidth != 0 || height % frameHeight != 0)
					throw new ArgumentException("FrameWidth/FrameHeight must divide the image dimensions");
				if ((long)frameCount > (width / frameWidth) * (height / frameHeight))
					throw new ArgumentException("FrameCount exceeds the atlas cells");
			}
		}
	}
}
