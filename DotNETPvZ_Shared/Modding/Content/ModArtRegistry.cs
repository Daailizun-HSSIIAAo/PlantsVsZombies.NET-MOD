// MOD 美术注册表。文件位于 <Mods>/<owner>/art/images/ 下，在首次使用时才解码。
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Sexy;

namespace Lawn.Modding
{
	public sealed class ModArtDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public string Path = string.Empty;
		public int FrameWidth;
		public int FrameHeight;
		public int FrameCount = 1;
		public bool PremultiplyAlpha = true;
	}

	/// <summary>按 Owner 隔离的 PNG/JPEG 图像运行时注册表（不支持 GIF）。可在 MOD 回调中安全调用。</summary>
	public static class ModArtRegistry
	{
		private sealed class Entry
		{
			public ModArtDefinition Def;
			public Image Image;
			public bool Attempted;
			public bool Failed;
			public bool Removed;
			public int RefCount;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static int sCacheVersion;
		internal static int CacheVersion { get { lock (sLock) return sCacheVersion; } }
		// 正在被租用的 Image 反向索引；即使所属定义已退役/替换，也必须能通过旧引用递减到 0 并释放纹理。
		private static readonly Dictionary<Image, Entry> sLeasedImages = new Dictionary<Image, Entry>();

		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }
		private static string Key(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return string.Empty;
			theId = theId.Trim();
			return theId.IndexOf(':') >= 0 ? theId : Owner + ":" + theId;
		}

		private static void Log(string msg)
		{
			ModDiagnostics.Log("Art", msg);
		}

		/// <summary>纯校验：复用注册规则检查定义，但不修改注册表/定义对象、不解码图像。无效时抛 ArgumentException。</summary>
		public static void ValidateArtDefinition(ModArtDefinition theDef)
		{
			string owner, local, normalized;
			ValidateArtDefinitionCore(theDef, out owner, out local, out normalized);
		}

		private static void ValidateArtDefinitionCore(ModArtDefinition theDef, out string owner, out string local, out string normalized)
		{
			if (theDef == null) throw new ArgumentNullException("theDef");
			local = (theDef.Id ?? string.Empty).Trim();
			if (local.Length == 0) throw new ArgumentException("Art Id is required", "theDef");
			int colon = local.IndexOf(':');
			if (colon == local.Length - 1) throw new ArgumentException("Art Id has no local name", "theDef");
			owner = Owner;
			if (colon > 0)
			{
				owner = local.Substring(0, colon);
				local = local.Substring(colon + 1);
			}
			else if (colon == 0) throw new ArgumentException("Art Id cannot start with ':'", "theDef");
			string path = (theDef.Path ?? string.Empty).Trim();
			if (path.Length == 0 || Path.IsPathRooted(path) || path.IndexOf('\0') >= 0)
				throw new ArgumentException("Art Path must be relative to art/images/", "theDef");
			normalized = path.Replace('\\', '/');
			string[] parts = normalized.Split('/');
			for (int i = 0; i < parts.Length; i++)
				if (parts[i] == ".." || parts[i] == "." || parts[i].Length == 0)
					throw new ArgumentException("Art Path must not contain empty, '.' or '..' segments", "theDef");
			if (normalized.StartsWith("/", StringComparison.Ordinal)) throw new ArgumentException("Art Path must be relative", "theDef");
			if ((theDef.FrameWidth < 0) || (theDef.FrameHeight < 0)) throw new ArgumentException("FrameWidth/FrameHeight cannot be negative", "theDef");
			if ((theDef.FrameWidth == 0) != (theDef.FrameHeight == 0)) throw new ArgumentException("FrameWidth and FrameHeight must both be set or both be zero", "theDef");
			if (theDef.FrameCount < 1) throw new ArgumentException("FrameCount must be at least 1", "theDef");
			if ((theDef.FrameWidth > 0) && ((long)theDef.FrameWidth * theDef.FrameHeight > 268435456L))
				throw new ArgumentException("Art frame size is unreasonable", "theDef");
			// 严格的注册契约：文件必须已存在、具有受支持的 PNG/JPEG 图像头、不超过 2048×2048 的尺寸上限；
			// 配置切片时，宽高还必须能被 FrameWidth/FrameHeight 整除，且 FrameCount 不超过图集总格数。
			ModResourceGuard.ValidateImage(owner, normalized, theDef.FrameWidth, theDef.FrameHeight, theDef.FrameCount);
		}

		public static ModArtDefinition RegisterArt(ModArtDefinition theDef)
		{
			string owner, local, normalized;
			ValidateArtDefinitionCore(theDef, out owner, out local, out normalized);
			theDef.OwnerId = owner;
			theDef.Id = local;
			theDef.NamespacedId = owner + ":" + local;
			theDef.Path = normalized;
			theDef.IsActive = true;
			Entry entry = new Entry { Def = theDef };
			lock (sLock)
			{
				Entry old;
				if (sEntries.TryGetValue(theDef.NamespacedId, out old))
				{
					// 同一个可变定义对象再次注册：保持旧 Entry 的资源/租约与活动状态，不能退役新对象自身。
					if (object.ReferenceEquals(old.Def, theDef)) { theDef.IsActive = true; return theDef; }
					RetireLocked(old);
				}
				sEntries[theDef.NamespacedId] = entry;
				sCacheVersion++;
				int artCount = 0;
				foreach (Entry item in sEntries.Values)
					if (string.Equals(item.Def.OwnerId, owner, StringComparison.OrdinalIgnoreCase)) artCount++;
				if (artCount > 64) Log("owner " + owner + " has " + artCount + " art definitions (suggested budget 64)");
			}
			return theDef;
		}

		private static void RetireLocked(Entry e)
		{
			if (e == null) return;
			e.Removed = true;
			if (e.Def != null) e.Def.IsActive = false;
			if (e.RefCount <= 0) DisposeEntry(e);
		}

		private static void DisposeEntry(Entry e)
		{
			if (e.Image != null)
			{
				sLeasedImages.Remove(e.Image);
				try { e.Image.Dispose(); } catch { }
				e.Image = null;
			}
			e.Failed = true;
		}

		public static bool UnregisterArt(string artId)
		{
			string key = Key(artId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry old;
				if (!sEntries.TryGetValue(key, out old)) return false;
				sEntries.Remove(key);
				sCacheVersion++;
				RetireLocked(old);
				return true;
			}
		}

		public static ModArtDefinition GetArtById(string artId)
		{
			ModArtDefinition d;
			TryGetArtById(artId, out d);
			return d;
		}

		public static bool TryGetArtById(string artId, out ModArtDefinition def)
		{
			def = null;
			string key = Key(artId);
			lock (sLock)
			{
				Entry e;
				if (sEntries.TryGetValue(key, out e)) { def = e.Def; return true; }
			}
			return false;
		}

		public static void RemoveArtsByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sEntries)
					if (string.Equals(kv.Value.Def.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry e = sEntries[keys[i]];
					sEntries.Remove(keys[i]);
					sCacheVersion++;
					RetireLocked(e);
				}
			}
		}

		public static string[] GetArtIdsByOwner(string ownerId)
		{
			List<string> ids = new List<string>();
			lock (sLock)
			{
				foreach (Entry e in sEntries.Values)
					if (string.Equals(e.Def.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) ids.Add(e.Def.Id);
			}
			return ids.ToArray();
		}

		private static string ModsRoot
		{
			get
			{
				if (!string.IsNullOrEmpty(ModLoader.ModsDirectory)) return ModLoader.ModsDirectory;
				return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			}
		}

		private static Entry LoadLocked(Entry e)
		{
			if (e == null || e.Removed || e.Failed || e.Image != null) return e;
			if (e.Attempted) return e;
			e.Attempted = true;
			Texture2D pendingTexture = null;
			try
			{
				Graphics g = GlobalStaticVars.g;
				GraphicsDevice device = null;
				if (g != null) device = g.GraphicsDevice;
				if (device == null)
				{
					e.Attempted = false; // 图形设备尚未就绪；在后续帧重试
					return e;
				}
				string root = Path.GetFullPath(Path.Combine(ModResourceGuard.ResolveModDirectory(e.Def.OwnerId), "art", "images"));
				string full = Path.GetFullPath(Path.Combine(root, e.Def.Path.Replace('/', Path.DirectorySeparatorChar)));
				if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
				{
					e.Failed = true;
					Log("path escapes image root: " + e.Def.NamespacedId);
					return e;
				}
				if (!File.Exists(full)) { e.Failed = true; Log("image file not found: " + full); return e; }
				int width, height;
				if (!ModResourceGuard.IsImagePath(e.Def.Path) || !ModResourceGuard.TryReadImageSize(full, out width, out height))
				{ e.Failed = true; Log("unsupported or unreadable image: " + e.Def.NamespacedId); return e; }
				if (width > ModResourceGuard.MaxImageDimension || height > ModResourceGuard.MaxImageDimension)
				{ e.Failed = true; Log("image exceeds 2048x2048: " + e.Def.NamespacedId); return e; }
				if (e.Def.FrameWidth > 0 && (width % e.Def.FrameWidth != 0 || height % e.Def.FrameHeight != 0))
				{ e.Failed = true; Log("frame does not divide image: " + e.Def.NamespacedId); return e; }
				Texture2D tex;
				using (FileStream fs = File.OpenRead(full))
				{
					tex = Texture2D.FromStream(device, fs);
				}
				pendingTexture = tex;
				if (tex == null) { e.Failed = true; return e; }
				if (e.Def.FrameWidth > 0)
				{
					if (tex.Width < e.Def.FrameWidth || tex.Height < e.Def.FrameHeight)
					{
						tex.Dispose(); e.Failed = true; Log("frame larger than image: " + e.Def.NamespacedId); return e;
					}
					int cells = (tex.Width / e.Def.FrameWidth) * (tex.Height / e.Def.FrameHeight);
					if (e.Def.FrameCount > cells) { tex.Dispose(); e.Failed = true; Log("FrameCount exceeds atlas cells: " + e.Def.NamespacedId); return e; }
				}
				if (e.Def.PremultiplyAlpha)
				{
					Color[] pixels = new Color[tex.Width * tex.Height];
					tex.GetData(pixels);
					for (int i = 0; i < pixels.Length; i++)
					{
						Color c = pixels[i];
						c.R = (byte)((c.R * c.A + 127) / 255);
						c.G = (byte)((c.G * c.A + 127) / 255);
						c.B = (byte)((c.B * c.A + 127) / 255);
						pixels[i] = c;
					}
					tex.SetData(pixels);
				}
				Image img = new Image(tex);
				if (e.Def.FrameWidth > 0)
				{
					img.mNumCols = Math.Max(1, tex.Width / e.Def.FrameWidth);
					img.mNumRows = Math.Max(1, tex.Height / e.Def.FrameHeight);
				}
				e.Image = img;
				if (img != null) sLeasedImages[img] = e;
				pendingTexture = null; // Image 已接管 Texture2D 所有权
			}
			catch (Exception ex)
			{
				if (pendingTexture != null) { try { pendingTexture.Dispose(); } catch { } pendingTexture = null; }
				e.Failed = true;
				e.Image = null;
				Log("failed to load " + e.Def.NamespacedId + ": " + ex.Message);
			}
			return e;
		}

		// 返回注册表托管的 Image（整图时即共享主图；分帧时返回指定帧的子区域 Image 包装，帧索引越界返回 null）。
		// 绘制不会修改该 Image，调用方不得释放或 Dispose 它；粒子等需要租约的代码通过 AcquireParticleImage 增加引用计数。
        internal static Image ResolveImage(string artId, int frameIndex = 0)
        {
            string key = Key(artId);
            if (key.Length == 0) return null;
            int colon = key.IndexOf(':');
            if (colon > 0)
            {
                Image packImage;
                if (Lawn.ResourcePacks.ResourcePackManager.TryGetImage(key.Substring(0, colon) + ":image/" + key.Substring(colon + 1), out packImage) && packImage != null) return packImage;
            }
            lock (sLock)
			{
				Entry e;
				if (!sEntries.TryGetValue(key, out e)) return null;
				LoadLocked(e);
				if (e.Image == null) return null;
				if (frameIndex < 0 || frameIndex >= e.Def.FrameCount)
				{
					Log("frame index out of range: " + key + "#" + frameIndex);
					return null;
				}
				if (e.Def.FrameWidth <= 0) return e.Image;
				int cols = e.Image.mNumCols;
				int sx = (frameIndex % cols) * e.Def.FrameWidth;
				int sy = (frameIndex / cols) * e.Def.FrameHeight;
				return new Image(e.Image, sx, sy, e.Def.FrameWidth, e.Def.FrameHeight);
			}
		}

		// 双来源解析：先查资源包覆盖，再查已注册的 MOD 美术（命中时递增该注册项的租约引用计数），最后回退到原版资源图集；
		// IMAGE_* 名称走资源包与原版图集路径，非 IMAGE_* 的本地名未注册时也会尝试加 IMAGE_ 前缀回退原版图集。
        internal static Image AcquireParticleImage(string imageId)
        {
            if (string.IsNullOrEmpty(imageId)) return null;
            string trimmed = imageId.Trim();
            Image packImage;
            if (trimmed.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase))
            {
                if (Lawn.ResourcePacks.ResourcePackManager.TryGetImage("pvz:image/" + trimmed, out packImage) && packImage != null) return packImage;
            }
            else
            {
                int c = trimmed.IndexOf(':');
                string logical = c > 0 ? (trimmed.StartsWith("pvz:", StringComparison.OrdinalIgnoreCase) && trimmed.Substring(c + 1).IndexOf("image/", StringComparison.OrdinalIgnoreCase) == 0 ? trimmed : trimmed.Substring(0, c) + ":image/" + trimmed.Substring(c + 1)) : Owner + ":image/" + trimmed;
                if (Lawn.ResourcePacks.ResourcePackManager.TryGetImage(logical, out packImage) && packImage != null) return packImage;
            }
            string key = Key(imageId);
			lock (sLock)
			{
				Entry e;
				if (sEntries.TryGetValue(key, out e))
				{
					LoadLocked(e);
					if (e.Image != null) { e.RefCount++; return e.Image; }
					return null;
				}
			}
			try
			{
				if (GlobalStaticVars.gSexyAppBase != null && GlobalStaticVars.gSexyAppBase.mResourceManager != null)
				{
					Image img = GlobalStaticVars.gSexyAppBase.mResourceManager.GetImageThrow(imageId.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase) ? imageId : "IMAGE_" + imageId);
					if (img != null) return img;
				}
			}
			catch { }
			Log("particle image not found: " + imageId);
			return null;
		}

		// 防具定义可能在另一个 MOD 持有 ModContext 时被求值，因此本地美术 Id 先按防具所属 Owner 解析
		// （含该 Owner 的资源包覆盖与注册项），未命中再回退到通常的双来源解析。
		internal static Image AcquireImageForOwner(string imageId, string ownerId)
		{
			if (string.IsNullOrEmpty(imageId)) return null;
            string raw = imageId.Trim();
            if (raw.Length == 0) return null;
            Image packImage;
            if (raw.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase))
            {
                if (Lawn.ResourcePacks.ResourcePackManager.TryGetImage("pvz:image/" + raw, out packImage) && packImage != null) return packImage;
                // 兼容原版图集公开字段名（如防具三态复用 IMAGE_REANIM_WALLNUT_BODY/CRACKED1/CRACKED2）。
                // 这些是已加载的原版常驻图集纹理，不走自定义资源租约/释放；仅在实际换装状态时解析，不在每帧路径。
                try
                {
                    System.Reflection.FieldInfo atlasField = typeof(AtlasResources).GetField(raw, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.IgnoreCase);
                    Image atlasImage = atlasField != null ? atlasField.GetValue(null) as Image : null;
                    if (atlasImage != null) return atlasImage;
                }
                catch { }
            }
            else if (!string.IsNullOrEmpty(ownerId) && raw.IndexOf(':') < 0)
            {
                if (Lawn.ResourcePacks.ResourcePackManager.TryGetImage(ownerId + ":image/" + raw, out packImage) && packImage != null) return packImage;
            }
            if (!string.IsNullOrEmpty(ownerId) && raw.IndexOf(':') < 0)
			{
				string ownerKey = ownerId + ":" + raw;
				lock (sLock)
				{
					Entry e;
					if (sEntries.TryGetValue(ownerKey, out e))
					{
						LoadLocked(e);
						if (e.Image != null) { e.RefCount++; return e.Image; }
						return null;
					}
				}
			}
			return AcquireParticleImage(raw);
		}

		// 种子包头像可以复用 MOD 自定义美术。分帧图集（FrameWidth/FrameHeight）会为请求的帧返回子区域 Image 包装；
		// 调用方绘制结束后仍必须通过 theLeasedImage 释放所租用的主图（无论返回的是主图、子区域包装还是整图回退）。
		internal static Image AcquireAvatarImageForOwner(string imageId, string ownerId, int frameIndex, out Image theLeasedImage)
		{
			theLeasedImage = null;
			if (string.IsNullOrEmpty(imageId)) return null;
			Image root = AcquireImageForOwner(imageId, ownerId);
			if (root == null) return null;
			theLeasedImage = root;
			string raw = imageId.Trim();
			if (raw.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase)) return root;
			string key = raw.IndexOf(':') >= 0 ? raw : (!string.IsNullOrEmpty(ownerId) ? ownerId + ":" + raw : string.Empty);
			if (key.Length == 0) return root;
			ModArtDefinition def = null;
			lock (sLock)
			{
				Entry e;
				if (sEntries.TryGetValue(key, out e) && e != null) def = e.Def;
			}
			if (def == null || def.FrameWidth <= 0 || def.FrameHeight <= 0) return root;
			int cols = root.mNumCols > 0 ? root.mNumCols : Math.Max(1, root.mWidth / def.FrameWidth);
			int frameCount = Math.Max(1, def.FrameCount);
			int frame = Math.Max(0, Math.Min(frameCount - 1, frameIndex));
			int sx = (frame % cols) * def.FrameWidth;
			int sy = (frame / cols) * def.FrameHeight;
			if (sx + def.FrameWidth > root.mWidth || sy + def.FrameHeight > root.mHeight) return root;
			if (frame == 0 && def.FrameWidth == root.mWidth && def.FrameHeight == root.mHeight) return root;
			try { return new Image(root, sx, sy, def.FrameWidth, def.FrameHeight); }
			catch { return root; }
		}

		internal static void ReleaseParticleImage(Image image)
		{
			if (image == null) return;
			lock (sLock)
			{
				Entry e;
				if (!sLeasedImages.TryGetValue(image, out e) || !ReferenceEquals(e.Image, image)) return;
				e.RefCount = Math.Max(0, e.RefCount - 1);
				if (e.Removed && e.RefCount == 0) DisposeEntry(e);
			}
		}
	}
}
