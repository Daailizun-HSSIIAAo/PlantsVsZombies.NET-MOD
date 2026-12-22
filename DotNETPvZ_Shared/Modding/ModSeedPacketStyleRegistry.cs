// ============================================================================
// MOD 种子包（卡槽卡片）背景样式注册表
// * 只替换卡片本体背景：费用条、灰化、冷却遮罩、Imitater 绿色叠层和原生交互都不变。
// * 样式可指定 SeedTypes（原始卡种，包括 IMITATER）和/或 Match 谓词；优先级高者生效。
// * 可以用 ArtId + FrameIndex 直接指定一张背景图，也可以用 Draw 自绘任意背景。
// * 样式成功后由系统在背景上补画植物头像；头像使用游戏自带的缓存植物图。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>绘制一张普通种子包时提供的只读上下文，供样式匹配和自绘使用。</summary>
	public sealed class ModSeedPacketContext
	{
		/// <summary>卡片槽里的原始卡种（Imitater 卡为 SEED_IMITATER；紫卡/升级卡按此判断）。</summary>
		public SeedType PacketType { get; internal set; }
		/// <summary>实际绘制植物头像所用的视觉卡种（已解析 Imitater、Lefteater 与自定义植物的 visualSeedType）。</summary>
		public SeedType VisualSeedType { get; internal set; }
		/// <summary>原始 Imitater 所模仿的卡种；不是 Imitater 或未指定时为 SEED_NONE。</summary>
		public SeedType ImitaterType { get; internal set; }
		public bool IsImitater { get { return this.PacketType == SeedType.SEED_IMITATER; } }
		public bool IsCustomPlant { get; internal set; }
		/// <summary>Plant.IsUpgrade(PacketType)：升级类卡片。</summary>
		public bool IsUpgrade { get; internal set; }
		/// <summary>原生费用底条按紫卡处理（非 Imitater 且 PacketType &gt;= SEED_GATLINGPEA）。</summary>
		public bool IsPurpleCard { get; internal set; }
		/// <summary>卡片实际植物是否生产阳光（向日葵、双子向日葵、阳光菇，或 MOD 声明 ProducesSun / 产阳光形态）；Imitater 按其被模仿的视觉植物判定。</summary>
		public bool IsSunProducer { get; internal set; }
		/// <summary>调用方传入的冷却/不可用压暗比例（0 表示未压暗）。标准种子包分底色、卡面、遮罩三趟绘制，背景回调通常收到 0；冷却黑条由原生 DrawOverlay 绘制，不要在 Draw 中重复画。需要预览遮罩时可显式调用 CreateContext 传值。</summary>
		public float PercentDark { get; internal set; }
		/// <summary>当前卡片灰化强度，255 为正常；小于 255 时，所有颜色会按该值压暗。</summary>
		public int Grayness { get; internal set; }
		public bool DrawBackground { get; internal set; }
		public bool DrawCostBackground { get; internal set; }
		/// <summary>背景逻辑宽度（原版种子包图集格宽，当前为 81）。</summary>
		public int Width { get; internal set; }
		/// <summary>背景逻辑高度（原版种子包图集格高，当前为 53）。</summary>
		public int Height { get; internal set; }
	}

	/// <summary>
	/// 卡片背景的受限绘图画布。坐标相对卡片左上角（0..Width / 0..Height），
	/// 所有绘制都被裁剪在卡片本体范围内，且不会改动游戏 Graphics 的颜色/混合状态。
	/// FillRect / DrawArt 的颜色会按 Grayness 统一压暗；Draw 自绘时请基于画笔颜色自行处理灰化。
	/// </summary>
	public sealed partial class ModSeedPacketCanvas
	{
		internal Graphics mGraphics;
		internal int mX;
		internal int mY;
		internal float mScaleX;
		internal float mScaleY;
		internal int mWidth;
		internal int mHeight;
		internal int mTint;
		internal string mOwnerId;

		internal ModSeedPacketCanvas(Graphics theGraphics, int theX, int theY, float theScaleX, float theScaleY, string theOwnerId, int theWidth, int theHeight, int theTint)
		{
			this.mGraphics = theGraphics;
			this.mX = theX;
			this.mY = theY;
			this.mScaleX = theScaleX;
			this.mScaleY = theScaleY;
			this.mOwnerId = theOwnerId;
			this.mWidth = theWidth;
			this.mHeight = theHeight;
			this.mTint = theTint;
		}

		/// <summary>逻辑宽度（与 ctx.Width 一致）。</summary>
		public int Width { get { return this.mWidth; } }
		/// <summary>逻辑高度（与 ctx.Height 一致）。</summary>
		public int Height { get { return this.mHeight; } }

		private static int Channel(int theValue)
		{
			return Math.Max(0, Math.Min(255, theValue));
		}

		private static int Tinted(int theValue, int theTint)
		{
			return Channel((Channel(theValue) * Channel(theTint) + 127) / 255);
		}

		private bool ClipRect(float x, float y, float w, float h, out int theX0, out int theY0, out int theX1, out int theY1)
		{
			theX0 = theY0 = theX1 = theY1 = 0;
			if (this.mGraphics == null || w <= 0f || h <= 0f || float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(w) || float.IsNaN(h)
				|| float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(w) || float.IsInfinity(h))
				return false;
			double left = Math.Max(0.0, x);
			double top = Math.Max(0.0, y);
			double right = Math.Min(this.mWidth, (double)x + w);
			double bottom = Math.Min(this.mHeight, (double)y + h);
			if (right <= left || bottom <= top) return false;
			theX0 = (int)Math.Round(left);
			theY0 = (int)Math.Round(top);
			theX1 = (int)Math.Round(right);
			theY1 = (int)Math.Round(bottom);
			return theX1 > theX0 && theY1 > theY0;
		}

		private int PixelX(int theLogicalX)
		{
			return this.mX + (int)Math.Round(theLogicalX * (double)this.mScaleX);
		}

		private int PixelY(int theLogicalY)
		{
			return this.mY + (int)Math.Round(theLogicalY * (double)this.mScaleY);
		}

		/// <summary>在卡片相对坐标 (x,y) 填充一个矩形；超出卡片本体的部分自动裁掉。</summary>
		public void FillRect(float x, float y, float w, float h, Color theColor)
		{
			if (theColor.A == 0) return;
			int x0, y0, x1, y1;
			if (!this.ClipRect(x, y, w, h, out x0, out y0, out x1, out y1)) return;
			int px0 = this.PixelX(x0);
			int py0 = this.PixelY(y0);
			int pw = this.PixelX(x1) - px0;
			int ph = this.PixelY(y1) - py0;
			if (pw <= 0 || ph <= 0) return;
			Graphics g = this.mGraphics;
			Color oldColor = g.GetColor();
			bool oldColorize = g.GetColorizeImages();
			Graphics.DrawMode oldMode = g.GetDrawMode();
			try
			{
				g.SetDrawMode(Graphics.DrawMode.DRAWMODE_NORMAL);
				g.SetColorizeImages(true);
				g.SetColor(new Color((byte)Tinted(theColor.R, this.mTint), (byte)Tinted(theColor.G, this.mTint), (byte)Tinted(theColor.B, this.mTint), theColor.A));
				g.FillRect(px0, py0, pw, ph);
			}
			finally
			{
				g.SetDrawMode(oldMode);
				g.SetColor(oldColor, false);
				g.SetColorizeImages(oldColorize);
			}
		}

		/// <summary>在卡片相对坐标画一个矩形边框。</summary>
		public void DrawRect(float x, float y, float w, float h, Color theColor, int theThickness = 1)
		{
			int t = Math.Max(1, theThickness);
			this.FillRect(x, y, w, t, theColor);
			this.FillRect(x, y + h - t, w, t, theColor);
			this.FillRect(x, y + t, t, Math.Max(0, h - 2 * t), theColor);
			this.FillRect(x + w - t, y + t, t, Math.Max(0, h - 2 * t), theColor);
		}

		/// <summary>
		/// 从已注册美术中绘制一帧到卡片相对矩形。artId 可用本地名/owner:artId/IMAGE_*；
		/// frame 为列（横向图集格），row 为行，rgb/a 的 0..255 值超出范围时截断。异常/找不到美术返回 false。
		/// </summary>
		public bool DrawArt(string theArtId, float x, float y, float w, float h, int theFrame = 0, int theRow = 0, int theR = 255, int theG = 255, int theB = 255, int theA = 255)
		{
			if (this.mGraphics == null || string.IsNullOrWhiteSpace(theArtId) || theA <= 0) return false;
			Image image = ModArtRegistry.AcquireImageForOwner(theArtId.Trim(), this.mOwnerId);
			if (image == null) return false;
			try
			{
				int cols = Math.Max(1, image.mNumCols);
				int rows = Math.Max(1, image.mNumRows);
				return this.DrawAcquiredArt(image, Math.Max(0, Math.Min(cols - 1, theFrame)), Math.Max(0, Math.Min(rows - 1, theRow)), x, y, w, h, theR, theG, theB, theA);
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("SeedPacketStyle", "DrawArt failed for " + theArtId + ": " + ex.Message);
				return false;
			}
			finally
			{
				try { ModArtRegistry.ReleaseParticleImage(image); } catch { }
			}
		}

		// Background art uses one linear FrameIndex (row-major), matching ModArtDefinition.FrameCount.
		internal bool DrawArtIndex(string theArtId, int theFrameIndex, int theR, int theG, int theB)
		{
			if (this.mGraphics == null || string.IsNullOrWhiteSpace(theArtId)) return false;
			Image image = ModArtRegistry.AcquireImageForOwner(theArtId.Trim(), this.mOwnerId);
			if (image == null) return false;
			try
			{
				int cols = Math.Max(1, image.mNumCols);
				int rows = Math.Max(1, image.mNumRows);
				int frame = Math.Max(0, Math.Min(cols * rows - 1, theFrameIndex));
				return this.DrawAcquiredArt(image, frame % cols, frame / cols, 0f, 0f, this.mWidth, this.mHeight, theR, theG, theB, 255);
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("SeedPacketStyle", "DrawArt failed for " + theArtId + ": " + ex.Message);
				return false;
			}
			finally
			{
				try { ModArtRegistry.ReleaseParticleImage(image); } catch { }
			}
		}

		private bool DrawAcquiredArt(Image image, int frame, int row, float x, float y, float w, float h, int theR, int theG, int theB, int theA)
		{
			int cw = image.GetCelWidth();
			int ch = image.GetCelHeight();
			if (cw <= 0 || ch <= 0) return false;
			int x0, y0, x1, y1;
			if (!this.ClipRect(x, y, w, h, out x0, out y0, out x1, out y1)) return false;
			// Map the clipped destination back to the corresponding source sub-rectangle.
			double u0 = (x0 - (double)x) / w;
			double v0 = (y0 - (double)y) / h;
			double u1 = (x1 - (double)x) / w;
			double v1 = (y1 - (double)y) / h;
			int sx = cw * frame + Math.Max(0, Math.Min(cw - 1, (int)Math.Round(cw * u0)));
			int sy = ch * row + Math.Max(0, Math.Min(ch - 1, (int)Math.Round(ch * v0)));
			int sw = Math.Max(1, Math.Min(cw - (sx - cw * frame), (int)Math.Round(cw * (u1 - u0))));
			int sh = Math.Max(1, Math.Min(ch - (sy - ch * row), (int)Math.Round(ch * (v1 - v0))));
			int px0 = this.PixelX(x0);
			int py0 = this.PixelY(y0);
			int pw = this.PixelX(x1) - px0;
			int ph = this.PixelY(y1) - py0;
			if (pw <= 0 || ph <= 0) return false;
			Graphics g = this.mGraphics;
			Color oldColor = g.GetColor();
			bool oldColorize = g.GetColorizeImages();
			Graphics.DrawMode oldMode = g.GetDrawMode();
			try
			{
				g.SetDrawMode(Graphics.DrawMode.DRAWMODE_NORMAL);
				g.SetColorizeImages(true);
				g.SetColor(new Color((byte)Tinted(theR, this.mTint), (byte)Tinted(theG, this.mTint), (byte)Tinted(theB, this.mTint), (byte)Channel(theA)));
				g.DrawImage(image, new TRect(px0, py0, pw, ph), new TRect(sx, sy, sw, sh));
			}
			finally
			{
				g.SetDrawMode(oldMode);
				g.SetColor(oldColor, false);
				g.SetColorizeImages(oldColorize);
			}
			return true;
		}
	}

	/// <summary>
	/// 一种可注册的卡槽卡片背景。Id 注册前是本地名，Register 返回后是 owner:local。
	/// ArtId 与 Draw 至少提供一个；同时提供时 Draw 优先。Draw 收到受限画布和上下文，
	/// 只能绘制卡片本体背景（原版尺寸 81×53）；系统会在成功后补画植物头像。
	/// </summary>
	public sealed class ModSeedPacketStyle
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		public string Name = string.Empty;
		/// <summary>背景美术 Id（本地名自动归属当前 MOD）。图片由注册表按 FrameIndex 绘制到卡片背景。</summary>
		public string ArtId = string.Empty;
		/// <summary>背景图集线性帧索引（按行优先，从 0 开始）。</summary>
		public int FrameIndex;
		/// <summary>
		/// 只匹配这些原始 PacketType；null 或空数组表示不限制卡种。Imitater 卡匹配 SEED_IMITATER，
		/// 而不是被模仿的卡种。
		/// </summary>
		public int[] SeedTypes;
		/// <summary>可选的额外条件（与 SeedTypes 同时满足才匹配）。每帧绘制都会调用，请保持轻量并避免修改注册表。</summary>
		public Predicate<ModSeedPacketContext> Match;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		/// <summary>
		/// 可选的完全自绘背景回调；参数为受限画布和上下文。抛出异常时记录日志并保留原生回退。
		/// 回调成功后系统会自动补画植物头像，因此这里只需绘制背景，不要再次绘制植物。
		/// </summary>
		public Action<ModSeedPacketCanvas, ModSeedPacketContext> Draw;
		public bool IsActive { get; internal set; }
	}

	public static class ModSeedPacketStyleRegistry
	{
		private sealed class Entry
		{
			public ModSeedPacketStyle Definition;
			public int[] SeedTypes;
			public Predicate<ModSeedPacketContext> Match;
			public Action<ModSeedPacketCanvas, ModSeedPacketContext> Draw;
			public string ArtId;
			public int FrameIndex;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sStyles = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static long sNextOrder;

		static ModSeedPacketStyleRegistry()
		{
			RegisterOfficial(new ModSeedPacketStyle
			{
				Id = ModOfficialSeedPacketStyles.BlueStyleId, Name = "官方·晴空蓝普通卡", Priority = ModOfficialSeedPacketStyles.BluePriority,
				Match = delegate(ModSeedPacketContext c) { return ModOfficialSeedPacketStyles.TryGetOfficialTheme(c, out ModOfficialSeedPacketTheme t) && t == ModOfficialSeedPacketTheme.Blue; },
				Draw = delegate(ModSeedPacketCanvas canvas, ModSeedPacketContext c) { ModOfficialSeedPacketStyles.Draw(canvas, ModOfficialSeedPacketTheme.Blue); }
			});
			RegisterOfficial(new ModSeedPacketStyle
			{
				Id = ModOfficialSeedPacketStyles.PurpleStyleId, Name = "官方·紫晶紫卡/升级卡", Priority = ModOfficialSeedPacketStyles.PurplePriority,
				Match = delegate(ModSeedPacketContext c) { return ModOfficialSeedPacketStyles.TryGetOfficialTheme(c, out ModOfficialSeedPacketTheme t) && t == ModOfficialSeedPacketTheme.Purple; },
				Draw = delegate(ModSeedPacketCanvas canvas, ModSeedPacketContext c) { ModOfficialSeedPacketStyles.Draw(canvas, ModOfficialSeedPacketTheme.Purple); }
			});
			RegisterOfficial(new ModSeedPacketStyle
			{
				Id = ModOfficialSeedPacketStyles.GoldStyleId, Name = "官方·鎏金阳光生产卡", Priority = ModOfficialSeedPacketStyles.GoldPriority,
				Match = delegate(ModSeedPacketContext c) { return ModOfficialSeedPacketStyles.TryGetOfficialTheme(c, out ModOfficialSeedPacketTheme t) && t == ModOfficialSeedPacketTheme.Gold; },
				Draw = delegate(ModSeedPacketCanvas canvas, ModSeedPacketContext c) { ModOfficialSeedPacketStyles.Draw(canvas, ModOfficialSeedPacketTheme.Gold); }
			});
		}

		private static void RegisterOfficial(ModSeedPacketStyle theStyle)
		{
			theStyle.OwnerId = ModOfficialSeedPacketStyles.OfficialOwner;
			theStyle.IsActive = true;
			Entry entry = new Entry
			{
				Definition = theStyle, Match = theStyle.Match, Draw = theStyle.Draw,
				ArtId = string.Empty, FrameIndex = 0, Priority = theStyle.Priority, Order = ++sNextOrder
			};
			sStyles[theStyle.Id] = entry;
		}

		private static string CallerOwner(Assembly theCaller)
		{
			string id = ModContext.ResolveOwner(theCaller).Id;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		private static string NormalizeKey(string theId, string theOwnerId)
		{
			string id = (theId ?? string.Empty).Trim();
			if (id.Length == 0 || id[0] == ':' || id[id.Length - 1] == ':') return string.Empty;
			return id.IndexOf(':') >= 0 ? id : theOwnerId + ":" + id;
		}

		/// <summary>
		/// 注册或覆盖一个卡片背景样式。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。定义字段会复制进注册表，
		/// 之后修改 ArtId / SeedTypes / Match / Draw / Priority 等字段不会改变已注册项；更新请重新 Register。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSeedPacketStyle Register(ModSeedPacketStyle theStyle)
		{
			if (theStyle == null) throw new ArgumentNullException("theStyle");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theStyle.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Seed packet style Id is required", "theStyle");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Seed packet style Id must be owner:local or a local name", "theStyle");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Seed packet style Id is malformed", "theStyle");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Seed packet style Id belongs to another owner; register under your own local name", "theStyle");
			}
			string normalizedId = owner + ":" + localId;
			string artId = (theStyle.ArtId ?? string.Empty).Trim();
			if (artId.Length > 0)
			{
				if (artId[0] == ':' || artId[artId.Length - 1] == ':')
					throw new ArgumentException("ArtId must be a local name or owner:artId", "theStyle");
				if (artId.IndexOf(':') < 0) artId = owner + ":" + artId;
			}
			if (artId.Length == 0 && theStyle.Draw == null)
				throw new ArgumentException("A seed packet style needs ArtId or Draw", "theStyle");
			if (theStyle.FrameIndex < 0) throw new ArgumentException("FrameIndex cannot be negative", "theStyle");
			int[] seedTypes = null;
			if (theStyle.SeedTypes != null && theStyle.SeedTypes.Length > 0)
			{
				seedTypes = new int[theStyle.SeedTypes.Length];
				for (int i = 0; i < seedTypes.Length; i++)
				{
					if (theStyle.SeedTypes[i] < 0)
						throw new ArgumentException("SeedTypes entries cannot be negative", "theStyle");
					seedTypes[i] = theStyle.SeedTypes[i];
				}
			}
			theStyle.OwnerId = owner;
			theStyle.Id = normalizedId;
			theStyle.ArtId = artId;
			if (string.IsNullOrEmpty(theStyle.Name)) theStyle.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theStyle;
			entry.SeedTypes = seedTypes;
			entry.Match = theStyle.Match;
			entry.Draw = theStyle.Draw;
			entry.ArtId = artId;
			entry.FrameIndex = theStyle.FrameIndex;
			entry.Priority = theStyle.Priority;
			lock (sLock)
			{
				// A definition instance is considered one live registration. Remove any earlier
				// key that still points at it so re-registering the same object cannot leave a
				// duplicate whose IsActive flag is later cleared by Unregister.
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sStyles)
					if (ReferenceEquals(kv.Value.Definition, theStyle)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sStyles.Remove(oldKeys[i]);
				Entry old;
				if (sStyles.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theStyle))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sStyles[normalizedId] = entry;
				theStyle.IsActive = true;
			}
			ModDiagnostics.Log("SeedPacketStyle", "registered " + normalizedId + " (priority " + theStyle.Priority + ")");
			return theStyle;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSeedPacketStyle GetStyle(string styleId)
		{
			ModSeedPacketStyle result;
			TryGetStyleCore(styleId, CallerOwner(Assembly.GetCallingAssembly()), out result);
			return result;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool TryGetStyle(string styleId, out ModSeedPacketStyle theStyle)
		{
			return TryGetStyleCore(styleId, CallerOwner(Assembly.GetCallingAssembly()), out theStyle);
		}

		private static bool TryGetStyleCore(string styleId, string theOwner, out ModSeedPacketStyle theStyle)
		{
			theStyle = null;
			string key = NormalizeKey(styleId, theOwner);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry entry;
				if (!sStyles.TryGetValue(key, out entry)) return false;
				theStyle = entry.Definition;
				return true;
			}
		}

		/// <summary>所有已注册样式的快照。</summary>
		public static ModSeedPacketStyle[] GetStyles()
		{
			lock (sLock)
			{
				ModSeedPacketStyle[] result = new ModSeedPacketStyle[sStyles.Count];
				int i = 0;
				foreach (Entry entry in sStyles.Values) result[i++] = entry.Definition;
				return result;
			}
		}

		/// <summary>注销一个样式；本地 Id 只能注销调用方自己的样式。返回 false 表示 Id 不存在或不属于调用方。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string styleId)
		{
			return UnregisterCore(styleId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string styleId, string theOwner)
		{
			if (string.IsNullOrEmpty(styleId)) return false;
			string key = NormalizeKey(styleId, theOwner);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry entry;
				if (!sStyles.TryGetValue(key, out entry)) return false;
				if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
				sStyles.Remove(key);
				entry.Definition.IsActive = false;
				return true;
			}
		}

		/// <summary>清理一个 MOD 注册的所有卡片背景（热重载/禁用）；不影响其他 MOD。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			// 官方内置样式永久存在，不允许任何 MOD 批量清理；替换请注册更高优先级样式。
			if (string.Equals(theOwnerId, ModOfficialSeedPacketStyles.OfficialOwner, StringComparison.OrdinalIgnoreCase)) return 0;
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sStyles)
					if (string.Equals(kv.Value.Definition.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sStyles[keys[i]];
					sStyles.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
			}
			return count;
		}

		/// <summary>构造普通种子包绘制上下文（供查询、测试与自定义绘制；绘制流程会填充相同字段）。</summary>
		public static ModSeedPacketContext CreateContext(SeedType thePacketType, SeedType theVisualSeedType, SeedType theImitaterType, float thePercentDark, int theGrayness, bool theDrawBackground, bool theDrawCostBackground)
		{
			ModSeedPacketContext ctx = new ModSeedPacketContext();
			ctx.PacketType = thePacketType;
			ctx.VisualSeedType = theVisualSeedType;
			ctx.ImitaterType = theImitaterType;
			ctx.IsCustomPlant = ModContentRegistry.IsCustomPlant((int)thePacketType);
			try { ctx.IsUpgrade = Plant.IsUpgrade(thePacketType); }
			catch { ctx.IsUpgrade = false; }
			ctx.IsPurpleCard = thePacketType != SeedType.SEED_IMITATER && thePacketType >= SeedType.SEED_GATLINGPEA;
			SeedType sunRole = thePacketType == SeedType.SEED_IMITATER && theVisualSeedType != SeedType.SEED_IMITATER && theVisualSeedType != SeedType.SEED_NONE
				? theVisualSeedType : thePacketType;
			ctx.IsSunProducer = ModOfficialSeedPacketStyles.IsSunProducerSeed(sunRole);
			ctx.PercentDark = thePercentDark;
			ctx.Grayness = theGrayness;
			ctx.DrawBackground = theDrawBackground;
			ctx.DrawCostBackground = theDrawCostBackground;
			// The vanilla card cel is 81x53; use its actual size so handlers and art paths
			// cover the same rectangle as DrawImageCel even if an atlas build differs.
			ctx.Width = Constants.SMALL_SEEDPACKET_WIDTH;
			ctx.Height = Constants.SMALL_SEEDPACKET_HEIGHT;
			try
			{
				Image atlas = AtlasResources.IMAGE_SEEDPACKETS;
				if (atlas != null && atlas.GetCelWidth() > 0 && atlas.GetCelHeight() > 0)
				{
					ctx.Width = atlas.GetCelWidth();
					ctx.Height = atlas.GetCelHeight();
				}
			}
			catch { }
			return ctx;
		}

		/// <summary>按上下文选出优先级最高的匹配样式，不绘制；无样式返回 null。</summary>
		public static ModSeedPacketStyle ResolveStyle(ModSeedPacketContext theContext)
		{
			Entry entry = ResolveEntry(theContext);
			return entry != null ? entry.Definition : null;
		}

		private static bool IsLive(Entry entry)
		{
			if (entry == null || !entry.Definition.IsActive) return false;
			lock (sLock)
			{
				Entry current;
				return sStyles.TryGetValue(entry.Definition.Id, out current) && ReferenceEquals(current, entry);
			}
		}

		private static Entry ResolveEntry(ModSeedPacketContext theContext)
		{
			if (theContext == null || !theContext.DrawBackground) return null;
			Entry[] entries;
			lock (sLock)
			{
				entries = new Entry[sStyles.Count];
				sStyles.Values.CopyTo(entries, 0);
			}
			Array.Sort(entries, CompareEntries);
			for (int i = 0; i < entries.Length; i++)
			{
				Entry entry = entries[i];
				if (!IsLive(entry)) continue;
				if (entry.SeedTypes != null)
				{
					bool found = false;
					int packet = (int)theContext.PacketType;
					for (int j = 0; j < entry.SeedTypes.Length; j++)
					{
						if (entry.SeedTypes[j] == packet) { found = true; break; }
					}
					if (!found) continue;
				}
				if (entry.Match != null)
				{
					bool matched = false;
					try { matched = entry.Match(theContext); }
					catch (Exception ex) { ModDiagnostics.Log("SeedPacketStyle", "Match failed for " + entry.Definition.Id + ": " + ex.Message); }
					if (!matched) continue;
				}
				return entry;
			}
			return null;
		}

		private static int CompareEntries(Entry a, Entry b)
		{
			int byPriority = b.Priority.CompareTo(a.Priority);
			return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
		}

		private static int ClampChannel(int theValue)
		{
			return Math.Max(0, Math.Min(255, theValue));
		}

		// Draws the cached plant avatar over the replacement background. The native seed cel
		// contains both border/background and avatar, so replacing only the cel would lose the
		// avatar. The cache image is the game's own small plant artwork and includes alpha.
		private static void DrawAvatar(Graphics g, ModSeedPacketContext ctx, int theLeft, int theTop, int theWidth, int theHeight, int theTileWidth, int theTileHeight)
		{
			SeedType visual = ctx.VisualSeedType;
			// 未指定被模仿植物时 VisualSeedType 仍为 SEED_IMITATER；缓存图集 10348 (CACHED_PLANT_48) 正是模仿者自身头像。
			if (visual < SeedType.SEED_PEASHOOTER || visual >= SeedType.NUM_SEED_TYPES) return;
			Image image;
			try
			{
				image = visual == SeedType.SEED_SPROUT ? AtlasResources.IMAGE_CACHED_MARIGOLD : AtlasResources.GetImageInAtlasById((int)(10300 + (int)visual));
			}
			catch { return; }
			if (image == null || image.mWidth <= 0 || image.mHeight <= 0) return;
			int drawW = Math.Max(1, (int)Math.Round((float)image.mWidth * theWidth / Math.Max(1, theTileWidth)));
			int drawH = Math.Max(1, (int)Math.Round((float)image.mHeight * theHeight / Math.Max(1, theTileHeight)));
			int drawX = theLeft + (theWidth - drawW) / 2;
			// Leave roughly two native pixels of bottom margin, like the native seed artwork.
			int drawY = theTop + theHeight - drawH - Math.Max(0, theHeight / 26);
			try
			{
				g.DrawImage(image, new TRect(drawX, drawY, drawW, drawH), new TRect(0, 0, image.mWidth, image.mHeight));
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("SeedPacketStyle", "avatar draw failed for " + ctx.PacketType + ": " + ex.Message);
			}
		}

		/// <summary>
		/// 由 SeedPacket.DrawSmallSeedPacket 调用。成功绘制背景（并补画头像）返回 true；
		/// 没有匹配样式、美术加载失败或回调异常返回 false，调用方随后绘制原生卡面。
		/// 异常被隔离，绝不影响卡片其余部分。
		/// </summary>
		internal static bool DrawBackground(Graphics g, float x, float y, ModSeedPacketContext ctx)
		{
			if (g == null || ctx == null) return false;
			Entry entry = ResolveEntry(ctx);
			if (entry == null) return false;
			try
			{
				float gx = g.mScaleX, gy = g.mScaleY;
				if (gx <= 0f || gy <= 0f || float.IsNaN(gx) || float.IsNaN(gy)) return false;
				Image atlas = AtlasResources.IMAGE_SEEDPACKETS;
				int tileW = ctx.Width, tileH = ctx.Height;
				if (atlas != null && atlas.GetCelWidth() > 0 && atlas.GetCelHeight() > 0)
				{
					tileW = atlas.GetCelWidth();
					tileH = atlas.GetCelHeight();
				}
				// Match Graphics.PrepareRectsForClipping for a cel drawn at the supplied position
				// through the caller's Graphics (which may be scaled, e.g. Scary Pot seed cards).
				int destLeft = (int)x + g.mTransX + (int)(g.mScaleOrigX * (float)tileW * ((1f - gx) / 2f));
				int destTop = (int)y + g.mTransY + (int)(g.mScaleOrigY * (float)tileH * ((1f - gy) / 2f));
				int destW = (int)((float)tileW * gx);
				int destH = (int)((float)tileH * gy);
				if (destW <= 0 || destH <= 0) return false;
				TRect clip = new TRect(destLeft, destTop, destW, destH).Intersection(g.mClipRect);
				if (clip.mWidth <= 0 || clip.mHeight <= 0) return false;

				Graphics surface = Graphics.GetNew(g);
				try
				{
					surface.SetScale(1f, 1f, 0f, 0f);
					surface.mTransX = 0;
					surface.mTransY = 0;
					surface.mClipRect = clip;
					int tint = ctx.Grayness != 255 ? ClampChannel(ctx.Grayness) : (ctx.PercentDark > 0f ? 128 : 255);
					ModSeedPacketCanvas canvas = new ModSeedPacketCanvas(surface, destLeft, destTop, (float)destW / tileW, (float)destH / tileH, entry.Definition.OwnerId, tileW, tileH, tint);
					bool drawn = false;
					if (entry.Draw != null)
					{
						try
						{
							entry.Draw(canvas, ctx);
							drawn = true;
						}
						catch (Exception ex)
						{
							ModDiagnostics.Log("SeedPacketStyle", "Draw failed for " + entry.Definition.Id + ": " + ex.Message);
							drawn = false;
						}
					}
					else if (!string.IsNullOrEmpty(entry.ArtId))
					{
						drawn = canvas.DrawArtIndex(entry.ArtId, entry.FrameIndex, 255, 255, 255);
					}
					if (!drawn) return false;
					DrawAvatar(surface, ctx, destLeft, destTop, destW, destH, tileW, tileH);
					return true;
				}
				finally
				{
					try { surface.PrepareForReuse(); } catch { }
				}
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("SeedPacketStyle", "background draw failed for " + entry.Definition.Id + ": " + ex.Message);
				return false;
			}
		}
	}
}
