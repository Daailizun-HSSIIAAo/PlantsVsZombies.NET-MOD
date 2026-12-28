// ============================================================================
// MOD 种子包（卡槽卡片）背景样式注册表
// * 只替换卡片本体背景：费用条、灰化、冷却遮罩、Imitater 绿色叠层和原生交互都不变。
// * 样式可指定 SeedTypes（原始卡种，包括 IMITATER）、FormIndex/FormIndices 形态筛选和/或 Match 谓词；优先级高者生效。
// * 可以用 ArtId + FrameIndex 直接指定一张背景图，也可以用 Draw 自绘任意背景。
// * 样式成功后由系统在背景上补画植物头像；默认使用游戏自带的缓存植物图，也可由 AvatarRule 使用 MOD 自定义美术、基础缓存图合成或植物动画快照。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Sexy;
using Sexy.TodLib;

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
		/// <summary>原生升级卡（紫卡）：由 Plant.IsUpgrade 精确判断，不含 Imitater、爆炸坚果/巨型坚果/幼苗/左向射手等特殊种子，也不含 MOD 自定义植物。</summary>
		public bool IsPurpleCard { get; internal set; }
		/// <summary>卡片实际植物是否生产阳光（向日葵、双子向日葵、阳光菇，或 MOD 声明 ProducesSun / 产阳光形态）；Imitater 按其被模仿的视觉植物判定。</summary>
		public bool IsSunProducer { get; internal set; }
		/// <summary>调用方传入的冷却/不可用压暗比例（0 表示未压暗）。标准种子包分底色、卡面、遮罩三趟绘制，背景回调通常收到 0；冷却黑条由原生 DrawOverlay 绘制，不要在 Draw 中重复画。需要预览遮罩时可显式调用 CreateContext 传值。灰化正常（Grayness=255）且 PercentDark&gt;0 时，画布按 128 统一压暗颜色。</summary>
		public float PercentDark { get; internal set; }
		/// <summary>当前卡片灰化强度，255 为正常；不等于 255 时画布把该值夹到 0..255 后统一压暗所有颜色的 RGB（优先于 PercentDark），等于 255 时才看 PercentDark。</summary>
		public int Grayness { get; internal set; }
		public bool DrawBackground { get; internal set; }
		public bool DrawCostBackground { get; internal set; }
		/// <summary>卡片实际生效的植物形态索引（已应用 FormPool 的主形态→次形态映射；没有多形态时一般为 0）。</summary>
		public int FormIndex { get; internal set; }
		/// <summary>卡片/卡槽保存的原始入场形态索引（SeedPacket.mModEntryFormIndex / ChosenSeed.mModEntryFormIndex）。</summary>
		public int ConfiguredFormIndex { get; internal set; }
		/// <summary>实际生效形态的命名空间稳定 Id（owner:formLocal）；单形态未注册形态时可能为空字符串。</summary>
		public string FormId { get; internal set; }
		/// <summary>实际生效形态的显示名；无形态信息时为空字符串。</summary>
		public string FormName { get; internal set; }
		/// <summary>该卡片对应植物是否启用了多个可切换形态。</summary>
		public bool HasMultipleForms { get; internal set; }
		/// <summary>背景逻辑宽度（原版种子包图集格宽，当前为 81）。</summary>
		public int Width { get; internal set; }
		/// <summary>背景逻辑高度（原版种子包图集格高，当前为 53）。</summary>
		public int Height { get; internal set; }
	}

	/// <summary>
	/// 卡片背景的受限绘图画布。坐标相对卡片左上角（0..Width / 0..Height），
	/// 所有绘制都被裁剪在卡片本体范围内，且不会改动游戏 Graphics 的颜色/混合状态。
	/// FillRect、DrawArt、DrawRect 及圆角绘制等画布方法的颜色都会按当前灰化/压暗强度（Grayness；灰化正常时为 PercentDark）自动压暗；
	/// Draw 回调直接使用这些受限画布方法即可，无需也不能自行改写底层 Graphics 的颜色或混合状态。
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

		// 背景美术使用单一的线性 FrameIndex（按行优先），与 ModArtDefinition.FrameCount 的帧顺序一致。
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
			// 把裁剪后的目标矩形反向映射到对应的源子矩形。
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
		/// ArtId 与 Draw 至少提供一个；同时提供时 Draw 优先并忽略 ArtId。Draw 收到受限画布和上下文，
		/// 只能绘制卡片本体背景（逻辑尺寸取当前种子包图集格，原版为 81×53）；成功后系统会补画植物头像（默认缓存植物图，也支持自定义美术/动画快照）。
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
		/// <summary>可选的精确形态索引筛选（按实际生效的 FormIndex 匹配）；null 表示不限制形态；注册时拒绝负值。</summary>
		public int? FormIndex;
		/// <summary>可选的形态索引集合筛选（按实际生效的 FormIndex 匹配）；null 或空数组表示不限制形态，注册时拒绝负值。与 FormIndex 同时提供时两者都需满足。</summary>
		public int[] FormIndices;
		/// <summary>可选的额外条件（与 SeedTypes/FormIndex/FormIndices 同时满足才匹配）。每次选择背景样式时都会调用；抛出异常会记录日志并按不匹配处理，请保持轻量并避免修改注册表。</summary>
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
			public int? FormIndex;
			public int[] FormIndices;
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
				ArtId = string.Empty, FrameIndex = 0, Priority = theStyle.Priority, Order = ++sNextOrder,
				FormIndex = null, FormIndices = null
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
			int? formIndex = null;
			if (theStyle.FormIndex.HasValue)
			{
				if (theStyle.FormIndex.Value < 0) throw new ArgumentException("FormIndex cannot be negative", "theStyle");
				formIndex = theStyle.FormIndex.Value;
			}
			int[] formIndices = null;
			if (theStyle.FormIndices != null && theStyle.FormIndices.Length > 0)
			{
				formIndices = new int[theStyle.FormIndices.Length];
				for (int i = 0; i < formIndices.Length; i++)
				{
					if (theStyle.FormIndices[i] < 0) throw new ArgumentException("FormIndices entries cannot be negative", "theStyle");
					formIndices[i] = theStyle.FormIndices[i];
				}
			}
			theStyle.OwnerId = owner;
			theStyle.Id = normalizedId;
			theStyle.ArtId = artId;
			if (string.IsNullOrEmpty(theStyle.Name)) theStyle.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theStyle;
			entry.SeedTypes = seedTypes;
			entry.FormIndex = formIndex;
			entry.FormIndices = formIndices;
			entry.Match = theStyle.Match;
			entry.Draw = theStyle.Draw;
			entry.ArtId = artId;
			entry.FrameIndex = theStyle.FrameIndex;
			entry.Priority = theStyle.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册。先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项，日后被 Unregister 误清 IsActive。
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
			ReleaseSnapshotsByOwner(theOwnerId);
			return count;
		}

		/// <summary>构造普通种子包绘制上下文（供查询、测试与自定义绘制；绘制流程会填充相同字段）。</summary>
		public static ModSeedPacketContext CreateContext(SeedType thePacketType, SeedType theVisualSeedType, SeedType theImitaterType, float thePercentDark, int theGrayness, bool theDrawBackground, bool theDrawCostBackground)
		{
			return CreateContext(thePacketType, theVisualSeedType, theImitaterType, thePercentDark, theGrayness, theDrawBackground, theDrawCostBackground, 0);
		}

		/// <summary>构造普通种子包绘制上下文，并附带卡片/卡槽的原始入场形态索引以及解析后的实际生效形态信息。</summary>
		public static ModSeedPacketContext CreateContext(SeedType thePacketType, SeedType theVisualSeedType, SeedType theImitaterType, float thePercentDark, int theGrayness, bool theDrawBackground, bool theDrawCostBackground, int theFormIndex)
		{
			ModSeedPacketContext ctx = new ModSeedPacketContext();
			ctx.PacketType = thePacketType;
			ctx.VisualSeedType = theVisualSeedType;
			ctx.ImitaterType = theImitaterType;
			ctx.IsCustomPlant = ModContentRegistry.IsCustomPlant((int)thePacketType);
			try { ctx.IsUpgrade = Plant.IsUpgrade(thePacketType); }
			catch { ctx.IsUpgrade = false; }
			try { ctx.IsPurpleCard = thePacketType != SeedType.SEED_IMITATER && Plant.IsUpgrade(thePacketType); }
			catch { ctx.IsPurpleCard = false; }
			SeedType sunRole = thePacketType == SeedType.SEED_IMITATER && theVisualSeedType != SeedType.SEED_IMITATER && theVisualSeedType != SeedType.SEED_NONE
				? theVisualSeedType : thePacketType;
			ctx.IsSunProducer = ModOfficialSeedPacketStyles.IsSunProducerSeed(sunRole);
			ctx.PercentDark = thePercentDark;
			ctx.Grayness = theGrayness;
			ctx.DrawBackground = theDrawBackground;
			ctx.DrawCostBackground = theDrawCostBackground;
			ctx.ConfiguredFormIndex = Math.Max(0, theFormIndex);
			int formSeed = thePacketType == SeedType.SEED_IMITATER && theImitaterType != SeedType.SEED_NONE ? (int)theImitaterType : (int)thePacketType;
			try
			{
				ctx.FormIndex = ModContentRegistry.GetEffectiveSeedBankEntryForm(formSeed, ctx.ConfiguredFormIndex);
				ctx.FormId = ModContentRegistry.GetPlantFormId(formSeed, ctx.FormIndex);
				ctx.FormName = ModContentRegistry.GetPlantFormName(formSeed, ctx.FormIndex);
				ctx.HasMultipleForms = ModContentRegistry.HasMultiplePlantFormsForSeed(formSeed);
			}
			catch
			{
				ctx.FormIndex = ctx.ConfiguredFormIndex;
				ctx.FormId = string.Empty;
				ctx.FormName = string.Empty;
				ctx.HasMultipleForms = false;
			}
			// 原版种子包图集格为 81x53；这里取图集格的实际尺寸，使回调与美术路径即使在不同图集构建下
			// 也能与 DrawImageCel 覆盖同一个矩形（取不到有效尺寸时回退到 Constants.SMALL_SEEDPACKET_WIDTH/HEIGHT）。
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
				if (entry.FormIndex.HasValue && theContext.FormIndex != entry.FormIndex.Value) continue;
				if (entry.FormIndices != null)
				{
					bool formFound = false;
					for (int j = 0; j < entry.FormIndices.Length; j++)
					{
						if (entry.FormIndices[j] == theContext.FormIndex) { formFound = true; break; }
					}
					if (!formFound) continue;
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

		/// <summary>
		/// 视觉卡种是否有对应的缓存植物头像（IMAGE_CACHED_PLANT_00..48，对应 PEASHOOTER..IMITATER）。
		/// 爆炸坚果、巨型坚果、幼苗、左向射手等特殊种没有独立缓存图，10300+seed 会越界落到缓存僵尸区；
		/// 它们的头像由 <see cref="TryGetAvatarPlan"/> 给出“基础植物缓存图 + 色调/翻转/缩放”的合成配方，再由 <see cref="TryGetAvatarRecipe"/> 与 DrawAvatar 取图绘制。
		/// </summary>
		internal static bool HasCachedPlantAvatar(SeedType visualSeed)
		{
			return visualSeed >= SeedType.SEED_PEASHOOTER && visualSeed <= SeedType.SEED_IMITATER;
		}

		// 现场合成头像的配方：基础缓存植物图 + 游戏内植物实际使用的颜色覆盖/水平翻转/缩放。
		// 特殊种没有独立缓存图，但它们在游戏里本来就是基础植物 reanimation 的变体。
		internal struct ModSeedPacketAvatarPlan
		{
			/// <summary>自定义头像美术 Id（ModArtRegistry / 资源包）；非空时忽略 SourceSeedType/IsMarigold。</summary>
			public string CustomArtId;
			/// <summary>解析本地 ArtId 时使用的归属 owner。</summary>
			public string CustomArtOwner;
			/// <summary>自定义美术为分帧图集时使用的帧索引。</summary>
			public int CustomArtFrame;
			/// <summary>非空表示头像由重动画快照离线渲染生成。</summary>
			public string SnapshotAnimationId;
			/// <summary>快照动画的播放轨道/动画层（空=自动）。</summary>
			public string SnapshotAnimationTrack;
			/// <summary>解析本地动画 Id 时使用的归属 owner。</summary>
			public string SnapshotAnimationOwner;
			/// <summary>快照取帧时间点（秒）。</summary>
			public float SnapshotAnimationTime;
			/// <summary>用于取 IMAGE_CACHED_PLANT 的基础植物种子；IsMarigold 时忽略。</summary>
			public SeedType SourceSeedType;
			public bool IsMarigold;
			public int TintR;
			public int TintG;
			public int TintB;
			public bool FlipX;
			public float Scale;
		}

		// 一条现场合成规则。新增特殊视觉种子（引擎新种子或 MOD 自定义植物复用的 visualSeedType）
		// 时只需在 sAvatarRules 里补一条，无需改绘制代码；未命中的普通视觉种子自动走缓存植物图，
		// 缓存也没有则回退原生卡面。
		private struct ModSeedPacketAvatarRule
		{
			public SeedType VisualSeedType;
			/// <summary>为 true 时，除了以 VisualSeedType 视觉卡种直接匹配外，原始卡种（非 Imitater 为 PacketType，Imitater 看被模仿卡种）等于规则自身的 VisualSeedType 时也匹配；用于左向射手等被折叠成其他视觉卡种的原始种子。</summary>
			public bool MatchOrigin;
			public SeedType SourceSeedType;
			public bool IsMarigold;
			public int TintR;
			public int TintG;
			public int TintB;
			public bool FlipX;
			public float Scale;
		}

		private static ModSeedPacketAvatarRule MakeAvatarRule(SeedType visual, SeedType source, int r = 255, int g = 255, int b = 255, bool flip = false, float scale = 1f, bool marigold = false, bool matchOrigin = false)
		{
			return new ModSeedPacketAvatarRule
			{
				VisualSeedType = visual, SourceSeedType = source, TintR = r, TintG = g, TintB = b,
				FlipX = flip, Scale = scale, IsMarigold = marigold, MatchOrigin = matchOrigin
			};
		}

		private static readonly ModSeedPacketAvatarRule[] sAvatarRules = new ModSeedPacketAvatarRule[]
		{
			// 爆炸坚果 = 墙坚果 reanim + mColorOverride(255,64,64)（Plant 初始化）。
			MakeAvatarRule(SeedType.SEED_EXPLODE_O_NUT, SeedType.SEED_WALLNUT, 255, 64, 64),
			// 巨型坚果 = 墙坚果 2 倍缩放（Plant.Draw）。
			MakeAvatarRule(SeedType.SEED_GIANT_WALLNUT, SeedType.SEED_WALLNUT, 255, 255, 255, false, 2f),
			// 左向射手 = 双发射手水平翻转（Plant.Draw）；卡面绘制会把视觉种子折叠成 SPROUT（共用图集第 51 格），
			// 所以还要按原始卡种匹配才能还原。
			MakeAvatarRule(SeedType.SEED_LEFTPEATER, SeedType.SEED_REPEATER, 255, 255, 255, true, 1f, false, true),
			// 幼苗 = 万寿菊缓存图（原版 DrawCachedPlant）。
			MakeAvatarRule(SeedType.SEED_SPROUT, SeedType.SEED_MARIGOLD, 255, 255, 255, false, 1f, true),
		};

		/// <summary>
		/// 解析卡面头像方案，不访问图集也不生成贴图（供查询、测试与实际绘制共用）。
		/// 返回 false 表示没有可用配方，调用方应回退原生卡面。
		/// 规则优先级：当前生效形态的 AvatarRule → 植物定义的 AvatarRule（有规则时依次取 ArtId 自定义美术、AnimationId 显式动画快照、SourceVisualSeed 指定的基础缓存图）。
		/// 未显式指定头像来源时：植物 Animations 中替换主体的重动画绑定会自动生成动画快照（可用 DisableAnimationSnapshot 关闭），否则按 VisualSeedType/原始卡种走原版特殊种子规则或缓存植物图。
		/// AvatarRule 的色调相乘、翻转取反、缩放相乘应用于所选基础配方；若形态未单独定义 AvatarRule，最后还会用形态 Tint 替换头像色调，与场上 ApplyFormTint 一致（该替换会覆盖植物级规则给出的头像色调）。
		/// </summary>
		internal static bool TryGetAvatarPlan(ModSeedPacketContext ctx, out ModSeedPacketAvatarPlan thePlan)
		{
			thePlan = new ModSeedPacketAvatarPlan();
			if (ctx == null) return false;
			SeedType visual = ctx.VisualSeedType;
			SeedType origin = ctx.PacketType == SeedType.SEED_IMITATER && ctx.ImitaterType != SeedType.SEED_NONE ? ctx.ImitaterType : ctx.PacketType;
			ModSeedPacketAvatarPlan plan = new ModSeedPacketAvatarPlan();
			plan.TintR = plan.TintG = plan.TintB = 255;
			plan.Scale = 1f;

			ModPlantDefinition plantDef = null;
			ModPlantFormDefinition formDef = null;
			try
			{
				int formSeed = (int)origin;
				plantDef = ModContentRegistry.GetPlantDefinition(formSeed);
				formDef = ModContentRegistry.GetResolvedFormDefinition(formSeed, ctx.FormIndex);
			}
			catch
			{
				plantDef = null;
				formDef = null;
			}
			bool fromFormRule = formDef != null && formDef.AvatarRule != null;
			ModPlantAvatarRule rule = fromFormRule ? formDef.AvatarRule : (plantDef != null ? plantDef.AvatarRule : null);

			string ruleOwner = fromFormRule ? formDef.OwnerId : (plantDef != null ? plantDef.OwnerId : null);
			bool hasBase = false;
			if (rule != null && !string.IsNullOrEmpty(rule.ArtId))
			{
				// 显式 ArtId（优先级最高，先于 AnimationId）：卡面底图直接使用 MOD 自己的美术（可复用场上植物同一张图）。
				plan.CustomArtId = rule.ArtId;
				plan.CustomArtOwner = ruleOwner;
				plan.CustomArtFrame = rule.ArtFrame;
				hasBase = true;
			}
			else if (rule != null && !string.IsNullOrEmpty(rule.AnimationId))
			{
				// 显式指定重动画：将指定时刻的一帧渲染成卡面头像。
				ModEntityAnimationBinding bodyBinding = FindBodyAnimationBinding(plantDef);
				plan.SnapshotAnimationId = rule.AnimationId;
				plan.SnapshotAnimationOwner = ruleOwner;
				plan.SnapshotAnimationTrack = !string.IsNullOrEmpty(rule.AnimationTrack)
					? rule.AnimationTrack
					: (bodyBinding != null && string.Equals(bodyBinding.ReanimationId.Trim(), rule.AnimationId, StringComparison.OrdinalIgnoreCase) ? (bodyBinding.PlayTrack ?? string.Empty).Trim() : string.Empty);
				plan.SnapshotAnimationTime = rule.AnimationTime;
				hasBase = true;
			}
			else if (rule != null && rule.SourceVisualSeed >= 0 && rule.SourceVisualSeed <= (int)SeedType.SEED_IMITATER)
			{
				plan.SourceSeedType = (SeedType)rule.SourceVisualSeed;
				hasBase = true;
			}
			else
			{
				// 植物用自定义重动画替换了主体外观时，自动取该动画渲染卡面头像（与场上实际外观一致）；
				// 可用 AvatarRule.DisableAnimationSnapshot 关闭，回退缓存图推导。
				ModEntityAnimationBinding bodyBinding = (rule == null || !rule.DisableAnimationSnapshot) ? FindBodyAnimationBinding(plantDef) : null;
				if (bodyBinding != null)
				{
					plan.SnapshotAnimationId = bodyBinding.ReanimationId.Trim();
					plan.SnapshotAnimationOwner = plantDef != null ? plantDef.OwnerId : null;
					plan.SnapshotAnimationTrack = rule != null && !string.IsNullOrEmpty(rule.AnimationTrack) ? rule.AnimationTrack : (bodyBinding.PlayTrack ?? string.Empty).Trim();
					plan.SnapshotAnimationTime = rule != null ? rule.AnimationTime : 0f;
					hasBase = true;
				}
				else
				{
					hasBase = TryGetBaseAvatarPlan(visual, origin, ref plan);
				}
			}
			if (!hasBase) return false;
			if (rule != null) ApplyAvatarRuleOverlay(ref plan, rule);
			// 多形态：形态未单独定义头像规则时，把形态 Tint 套到卡面头像上（与场上 ApplyFormTint 覆盖 reanimation 颜色一致）。
			if (!fromFormRule && formDef != null && (formDef.TintR != 255 || formDef.TintG != 255 || formDef.TintB != 255))
			{
				plan.TintR = ClampChannel(formDef.TintR);
				plan.TintG = ClampChannel(formDef.TintG);
				plan.TintB = ClampChannel(formDef.TintB);
			}
			thePlan = plan;
			return true;
		}

		// 找植物定义里的主体动画绑定（ParentTrack 为空、替换主体外观的那一条）。
		private static ModEntityAnimationBinding FindBodyAnimationBinding(ModPlantDefinition thePlantDef)
		{
			if (thePlantDef == null || thePlantDef.Animations == null) return null;
			for (int i = 0; i < thePlantDef.Animations.Count; i++)
			{
				ModEntityAnimationBinding b = thePlantDef.Animations[i];
				if (b != null && !string.IsNullOrWhiteSpace(b.ReanimationId) && string.IsNullOrWhiteSpace(b.ParentTrack)) return b;
			}
			return null;
		}

		// 未配置显式规则时的默认配方：原版特殊种子规则 → 普通缓存植物图。
		private static bool TryGetBaseAvatarPlan(SeedType visual, SeedType origin, ref ModSeedPacketAvatarPlan thePlan)
		{
			for (int i = 0; i < sAvatarRules.Length; i++)
			{
				ModSeedPacketAvatarRule rule = sAvatarRules[i];
				if (rule.VisualSeedType != visual && !(rule.MatchOrigin && rule.VisualSeedType == origin)) continue;
				thePlan.SourceSeedType = rule.SourceSeedType;
				thePlan.IsMarigold = rule.IsMarigold;
				thePlan.TintR = rule.TintR;
				thePlan.TintG = rule.TintG;
				thePlan.TintB = rule.TintB;
				thePlan.FlipX = rule.FlipX;
				thePlan.Scale = rule.Scale;
				return true;
			}
			if (HasCachedPlantAvatar(visual))
			{
				thePlan.SourceSeedType = visual;
				return true;
			}
			return false;
		}

		// 把 MOD 定义的头像规则叠加到基础配方：色调相乘（255 为不变）、翻转取反、缩放相乘。
		private static void ApplyAvatarRuleOverlay(ref ModSeedPacketAvatarPlan thePlan, ModPlantAvatarRule theRule)
		{
			thePlan.TintR = ClampChannel(thePlan.TintR * ClampChannel(theRule.TintR) / 255);
			thePlan.TintG = ClampChannel(thePlan.TintG * ClampChannel(theRule.TintG) / 255);
			thePlan.TintB = ClampChannel(thePlan.TintB * ClampChannel(theRule.TintB) / 255);
			if (theRule.FlipX) thePlan.FlipX = !thePlan.FlipX;
			float scale = theRule.Scale;
			if (!float.IsNaN(scale) && !float.IsInfinity(scale) && scale > 0f)
			{
				thePlan.Scale = Math.Max(0.05f, Math.Min(16f, thePlan.Scale * scale));
			}
		}

		private static bool TryGetAvatarRecipe(ModSeedPacketContext ctx, out ModSeedPacketAvatarPlan thePlan, out Image theImage, out Image theLeasedImage)
		{
			theImage = null;
			theLeasedImage = null;
			if (!TryGetAvatarPlan(ctx, out thePlan)) return false;
			if (!string.IsNullOrEmpty(thePlan.SnapshotAnimationId))
			{
				if (!TryGetSnapshotImage(thePlan, out theImage))
				{
					RequestSnapshot(thePlan);
					return false;
				}
			}
			else try
			{
				if (!string.IsNullOrEmpty(thePlan.CustomArtId))
				{
					theImage = ModArtRegistry.AcquireAvatarImageForOwner(thePlan.CustomArtId, thePlan.CustomArtOwner, thePlan.CustomArtFrame, out theLeasedImage);
				}
				else
				{
					theImage = thePlan.IsMarigold
						? AtlasResources.IMAGE_CACHED_MARIGOLD
						: AtlasResources.GetImageInAtlasById((int)(10300 + (int)thePlan.SourceSeedType));
				}
			}
			catch
			{
				theImage = null;
				theLeasedImage = null;
			}
			if (theImage == null || theImage.mWidth <= 0 || theImage.mHeight <= 0)
			{
				if (theLeasedImage != null) { try { ModArtRegistry.ReleaseParticleImage(theLeasedImage); } catch { } theLeasedImage = null; }
				return false;
			}
			return true;
		}

		// 原版投手类植物（卷心菜/玉米/西瓜/冰西瓜）的缓存头像偏右下，右下角阳光弧形边框会压住脸。
		// 以 81×53 原生卡面为基准把 avatar 左移 15px；实际卡槽缩放时等比换算，并限制不超过卡槽宽度的 1/5。
		private const float CatapultAvatarShiftBase = 15f;

		/// <summary>投手类卡种（含模仿者）的头像左移像素数；其余卡种为 0。</summary>
		internal static int GetAvatarShiftX(ModSeedPacketContext ctx, int theWidth, int theTileWidth)
		{
			if (ctx == null) return 0;
			SeedType visual = ctx.VisualSeedType;
			bool isCatapult = visual == SeedType.SEED_CABBAGEPULT || visual == SeedType.SEED_KERNELPULT
				|| visual == SeedType.SEED_MELONPULT || visual == SeedType.SEED_WINTERMELON;
			if (!isCatapult && ctx.PacketType == SeedType.SEED_IMITATER)
			{
				SeedType origin = ctx.ImitaterType;
				isCatapult = origin == SeedType.SEED_CABBAGEPULT || origin == SeedType.SEED_KERNELPULT
					|| origin == SeedType.SEED_MELONPULT || origin == SeedType.SEED_WINTERMELON;
			}
			if (!isCatapult) return 0;
			int width = Math.Max(1, theWidth);
			int tileW = Math.Max(1, theTileWidth);
			int shift = (int)Math.Round(CatapultAvatarShiftBase * width / tileW);
			return Math.Max(0, Math.Min(shift, width / 5));
		}

		// 在替换后的背景上补画植物头像。原版种子包图集格同时包含边框/底色和头像，因此只替换图集格会丢失头像；
		// 缓存图是游戏自带的植物小图，自带透明通道（也可改用 MOD 自定义美术或动画快照头像）。
		private static void DrawAvatar(Graphics g, ModSeedPacketContext ctx, int theLeft, int theTop, int theWidth, int theHeight, int theTileWidth, int theTileHeight)
		{
			ModSeedPacketAvatarPlan plan;
			Image image;
			Image leasedImage;
			if (!TryGetAvatarRecipe(ctx, out plan, out image, out leasedImage)) return;
			int tileW = Math.Max(1, theTileWidth);
			int tileH = Math.Max(1, theTileHeight);
			float scale = plan.Scale > 0f ? plan.Scale : 1f;
			int drawW = Math.Max(1, (int)Math.Round((float)image.mWidth * scale * theWidth / tileW));
			int drawH = Math.Max(1, (int)Math.Round((float)image.mHeight * scale * theHeight / tileH));
			int drawX = theLeft + (theWidth - drawW) / 2 - GetAvatarShiftX(ctx, theWidth, tileW);
			int drawY;
			if (scale > 1f)
			{
				// 巨型坚果等放大特写：像原生卡面一样居中放大，超出卡槽的部分由 surface 的裁剪矩形裁掉。
				drawY = theTop + (theHeight - drawH) / 2;
			}
			else
			{
				// 像原版种子图那样，在底部留出大约两个原生像素的边距。
				drawY = theTop + theHeight - drawH - Math.Max(0, theHeight / 26);
			}
			Color oldColor = g.GetColor();
			bool oldColorize = g.GetColorizeImages();
			try
			{
				bool needsTint = plan.TintR != 255 || plan.TintG != 255 || plan.TintB != 255;
				if (needsTint)
				{
					// surface 已带有调用方设置的灰化/压暗颜色；把现场合成色调乘上去而不是覆盖。
					int baseR = oldColorize ? (int)oldColor.R : 255;
					int baseG = oldColorize ? (int)oldColor.G : 255;
					int baseB = oldColorize ? (int)oldColor.B : 255;
					g.SetColorizeImages(true);
					g.SetColor(new Color((byte)ClampChannel(baseR * plan.TintR / 255), (byte)ClampChannel(baseG * plan.TintG / 255), (byte)ClampChannel(baseB * plan.TintB / 255), oldColor.A));
				}
				TRect dest = new TRect(drawX, drawY, drawW, drawH);
				// 镜像重载内部会自行加 image.mS/mT（sourceOffsetsUsed），源矩形从 0 开始即可。
				TRect src = new TRect(0, 0, image.mWidth, image.mHeight);
				if (plan.FlipX)
					g.DrawImageMirror(image, dest, src);
				else
					g.DrawImage(image, dest, src);
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("SeedPacketStyle", "avatar draw failed for " + ctx.PacketType + ": " + ex.Message);
			}
			finally
			{
				try
				{
					if (plan.TintR != 255 || plan.TintG != 255 || plan.TintB != 255)
					{
						g.SetColor(oldColor, false);
						g.SetColorizeImages(oldColorize);
					}
				}
				catch { }
				if (leasedImage != null)
				{
					try { ModArtRegistry.ReleaseParticleImage(leasedImage); } catch { }
				}
			}
		}

		/// <summary>
		/// 由 SeedPacket.DrawSmallSeedPacket（以及最终掉落种子包路径的 DrawFinalSeedPacket）调用。找到匹配样式且头像方案可用时，
		/// 在受限画布上绘制背景并补画头像后返回 true；没有匹配样式、头像配方不可用、动画快照尚未生成（会在此请求生成）、美术加载/绘制失败、Draw 回调异常、参数或裁剪区域无效时返回 false，调用方随后绘制原生卡面。
		/// 所有异常均被隔离并记录诊断，不会影响卡片其余部分。
		/// </summary>
		internal static bool DrawBackground(Graphics g, float x, float y, ModSeedPacketContext ctx)
		{
			return DrawBackground(g, x, y, ctx, 1f);
		}

		/// <summary>
		/// 与 DrawBackground 相同，但允许额外缩放 extraScale（用于通关掉落的最终种子包等居中缩放绘制的卡片）。g 或 ctx 为 null、extraScale 非正或非有限、或合成后的缩放非正/含 NaN 时直接返回 false。
		/// </summary>
		internal static bool DrawBackground(Graphics g, float x, float y, ModSeedPacketContext ctx, float extraScale)
		{
			if (g == null || ctx == null || extraScale <= 0f || float.IsNaN(extraScale) || float.IsInfinity(extraScale)) return false;
			Entry entry = ResolveEntry(ctx);
			if (entry == null) return false;
			// 没有可用头像配方（未知自定义视觉种子等）时回退原生卡面，避免缺头像或画错植物。
			ModSeedPacketAvatarPlan avatarPlan;
			if (!TryGetAvatarPlan(ctx, out avatarPlan)) return false;
			// 动画快照头像尚未生成时先回退原生卡面，等逻辑帧渲染完成后下一帧再启用自定义背景。
			if (!string.IsNullOrEmpty(avatarPlan.SnapshotAnimationId) && !IsSnapshotReady(avatarPlan))
			{
				RequestSnapshot(avatarPlan);
				return false;
			}
			try
			{
				float gx = g.mScaleX * extraScale, gy = g.mScaleY * extraScale;
				if (gx <= 0f || gy <= 0f || float.IsNaN(gx) || float.IsNaN(gy)) return false;
				Image atlas = AtlasResources.IMAGE_SEEDPACKETS;
				int tileW = ctx.Width, tileH = ctx.Height;
				if (atlas != null && atlas.GetCelWidth() > 0 && atlas.GetCelHeight() > 0)
				{
					tileW = atlas.GetCelWidth();
					tileH = atlas.GetCelHeight();
				}
				// 与 Graphics.PrepareRectsForClipping 对“通过调用方 Graphics 在给定位置绘制图集格”的计算保持一致
				// （调用方 Graphics 可能带缩放与平移，例如 Scary Pot 的种子包卡片）。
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

		/// <summary>
		/// 为通关后掉落在棋盘上、点击可进入奖励界面的最终种子包绘制自定义卡槽样式。
		/// 位置与缩放对齐 TodCommon.TodDrawImageCenterScaledF；返回 false 时调用方回退原生图集。
		/// </summary>
		internal static bool DrawFinalSeedPacket(Graphics g, float posX, float posY, float scale, SeedType seedType, bool doTexelOffset)
		{
			if (g == null || scale <= 0f || float.IsNaN(scale) || float.IsInfinity(scale)) return false;
			Image atlas = AtlasResources.IMAGE_SEEDPACKETS;
			if (atlas == null) return false;
			float tileW = atlas.GetCelWidth(), tileH = atlas.GetCelHeight();
			if (tileW <= 0 || tileH <= 0) return false;
			if (doTexelOffset) { tileW -= 1f; tileH -= 1f; }
			float x, y, extraScale;
			if (scale == 1f)
			{
				x = (int)posX;
				y = (int)posY;
				extraScale = 1f;
			}
			else
			{
				extraScale = scale;
				x = posX - tileW * scale * 0.5f;
				y = posY - tileH * scale * 0.5f;
			}
			SeedType visual = seedType;
			if (visual == SeedType.SEED_LEFTPEATER) visual = SeedType.SEED_SPROUT;
			try
			{
				if (ModContentRegistry.IsCustomPlant((int)visual))
					visual = (SeedType)ModContentRegistry.GetVisualSeedType((int)visual);
			}
			catch { }
			ModSeedPacketContext ctx = CreateContext(seedType, visual, SeedType.SEED_NONE, 0f, 255, true, false);
			return DrawBackground(g, x, y, ctx, extraScale);
		}
		// ===================== 动画快照头像（用植物自身动画离线渲染卡面小图） =====================
		// 原理：在逻辑帧（LawnApp.UpdateFrames → ProcessPendingSnapshots）里把植物主体重动画的一帧
		// 渲染到 MemoryImage(RenderTarget)，裁剪透明边后拷贝为独立小贴图缓存；绘制期只做图片拷贝，
		// 不打断游戏绘制批次，也不需要 MOD 额外准备卡面美术。
		// 注意：PrimitiveBatch 用 800x480 虚拟坐标投影，离屏渲染把 Viewport 设为 800x480（落在 1024x512
		// 的 RenderTarget 内）按 1:1 像素输出，避免 800x480 画面被拉伸到方形贴图。

		private const int SnapshotCanvasWidth = 800;
		private const int SnapshotCanvasHeight = 480;
		private const int SnapshotOriginX = 400;
		private const int SnapshotOriginY = 432;
		private const int SnapshotPerTickBudget = 4;

		private sealed class SnapshotEntry
		{
			public string OwnerId;
			public Image Frame;
			public bool Failed;
		}

		private struct SnapshotRequest
		{
			public string Key;
			public string AnimationId;
			public string OwnerId;
			public string Track;
			public float Time;
			public SnapshotEntry Entry;
		}

		private static readonly object sSnapshotLock = new object();
		private static readonly Dictionary<string, SnapshotEntry> sSnapshots = new Dictionary<string, SnapshotEntry>(StringComparer.OrdinalIgnoreCase);
		private static readonly Queue<SnapshotRequest> sSnapshotQueue = new Queue<SnapshotRequest>();

		private static string SnapshotKey(string theOwnerId, string theAnimationId, string theTrack, float theTime)
		{
			float safeTime = float.IsNaN(theTime) || float.IsInfinity(theTime) || theTime < 0f ? 0f : theTime;
			int ms = (int)Math.Round(safeTime * 1000f);
			return (theOwnerId ?? string.Empty).Trim().ToLowerInvariant() + "|" + (theAnimationId ?? string.Empty).Trim().ToLowerInvariant()
				+ "|" + (theTrack ?? string.Empty).Trim().ToLowerInvariant() + "|" + ms.ToString();
		}

		private static bool IsSnapshotReady(ModSeedPacketAvatarPlan thePlan)
		{
			if (string.IsNullOrEmpty(thePlan.SnapshotAnimationId)) return false;
			string key = SnapshotKey(thePlan.SnapshotAnimationOwner, thePlan.SnapshotAnimationId, thePlan.SnapshotAnimationTrack, thePlan.SnapshotAnimationTime);
			lock (sSnapshotLock)
			{
				SnapshotEntry e;
				return sSnapshots.TryGetValue(key, out e) && e != null && e.Frame != null && !e.Failed;
			}
		}

		private static bool TryGetSnapshotImage(ModSeedPacketAvatarPlan thePlan, out Image theImage)
		{
			theImage = null;
			if (string.IsNullOrEmpty(thePlan.SnapshotAnimationId)) return false;
			string key = SnapshotKey(thePlan.SnapshotAnimationOwner, thePlan.SnapshotAnimationId, thePlan.SnapshotAnimationTrack, thePlan.SnapshotAnimationTime);
			lock (sSnapshotLock)
			{
				SnapshotEntry e;
				if (!sSnapshots.TryGetValue(key, out e) || e == null || e.Frame == null || e.Failed) return false;
				theImage = e.Frame;
				return true;
			}
		}

		private static void RequestSnapshot(ModSeedPacketAvatarPlan thePlan)
		{
			if (string.IsNullOrEmpty(thePlan.SnapshotAnimationId)) return;
			string key = SnapshotKey(thePlan.SnapshotAnimationOwner, thePlan.SnapshotAnimationId, thePlan.SnapshotAnimationTrack, thePlan.SnapshotAnimationTime);
			lock (sSnapshotLock)
			{
				if (sSnapshots.ContainsKey(key)) return;
				SnapshotEntry entry = new SnapshotEntry { OwnerId = thePlan.SnapshotAnimationOwner ?? string.Empty };
				sSnapshots[key] = entry;
				if (sSnapshotQueue.Count >= 64) { sSnapshots.Remove(key); return; }
				sSnapshotQueue.Enqueue(new SnapshotRequest
				{
					Key = key,
					AnimationId = thePlan.SnapshotAnimationId,
					OwnerId = thePlan.SnapshotAnimationOwner,
					Track = thePlan.SnapshotAnimationTrack,
					Time = thePlan.SnapshotAnimationTime,
					Entry = entry
				});
			}
		}

		internal static void ReleaseSnapshotsByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return;
			List<SnapshotEntry> removed = null;
			lock (sSnapshotLock)
			{
				List<string> keys = null;
				foreach (KeyValuePair<string, SnapshotEntry> kv in sSnapshots)
				{
					if (kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						if (keys == null) keys = new List<string>();
						keys.Add(kv.Key);
						if (removed == null) removed = new List<SnapshotEntry>();
						removed.Add(kv.Value);
					}
				}
				if (keys != null) for (int i = 0; i < keys.Count; i++) sSnapshots.Remove(keys[i]);
			}
			if (removed != null)
			{
				for (int i = 0; i < removed.Count; i++)
				{
					try { if (removed[i].Frame != null) removed[i].Frame.Dispose(); } catch { }
					removed[i].Frame = null;
				}
			}
		}

		/// <summary>每个逻辑帧由 LawnApp.UpdateFrames 调用：分批把待生成的动画快照渲染成贴图。</summary>
		internal static void ProcessPendingSnapshots()
		{
			// 只在帧间（逻辑更新阶段）切渲染目标；若正处于绘制批次中则等下一帧再生成。
			if (Graphics.IsSpriteBatchBegan || Graphics.gPrimitiveBatch == null || Graphics.gPrimitiveBatch.HasBegun) return;
			int budget = SnapshotPerTickBudget;
			while (budget-- > 0)
			{
				SnapshotRequest req;
				lock (sSnapshotLock)
				{
					if (sSnapshotQueue.Count == 0) return;
					req = sSnapshotQueue.Dequeue();
				}
				try { GenerateSnapshot(req); }
				catch (Exception ex) { MarkSnapshotFailed(req, ex.Message); }
			}
		}

		private static void MarkSnapshotFailed(SnapshotRequest theRequest, string theReason)
		{
			lock (sSnapshotLock)
			{
				SnapshotEntry e;
				if (sSnapshots.TryGetValue(theRequest.Key, out e) && e != null && ReferenceEquals(e, theRequest.Entry) && e.Frame == null)
				{
					e.Failed = true;
					ModDiagnostics.Log("SeedPacketStyle", "avatar snapshot failed (" + theRequest.AnimationId + "): " + theReason);
				}
			}
		}

		private static string ChooseSnapshotTrack(Reanimation theAnim, ReanimatorDefinition theDef, ReanimationType theOriginalType, string thePreferred)
		{
			if (!string.IsNullOrWhiteSpace(thePreferred))
			{
				string p = thePreferred.Trim();
				if (theAnim.TrackExists(p)) return p;
			}
			if (theAnim.TrackExists("anim_idle")) return "anim_idle";
			if (theAnim.TrackExists("anim_walk")) return "anim_walk";
			if (theOriginalType != ReanimationType.REANIM_NONE) return "anim_idle";
			if (theDef != null && theDef.mTrackCount > 0 && theDef.mTracks != null && theDef.mTracks.Length > 0 && theDef.mTracks[0] != null)
				return theDef.mTracks[0].mName;
			return null;
		}

		private static void GenerateSnapshot(SnapshotRequest theRequest)
		{
			lock (sSnapshotLock)
			{
				SnapshotEntry cur;
				if (!sSnapshots.TryGetValue(theRequest.Key, out cur) || !ReferenceEquals(cur, theRequest.Entry)) return;
			}
			if (GraphicsState.mGraphicsDeviceManager == null || GraphicsState.mGraphicsDeviceManager.GraphicsDevice == null || Graphics.gPrimitiveBatch == null)
			{
				MarkSnapshotFailed(theRequest, "graphics device is not ready");
				return;
			}
			ReanimatorDefinition def; ReanimationType original; long token; string canonical; ModReanimRegistry.Entry reanimEntry;
			if (!ModEntityAnimationApi.TryResolveAnimation(theRequest.AnimationId, theRequest.OwnerId, out def, out original, out token, out canonical, out reanimEntry)
				|| def == null || def.mTrackCount <= 0 || def.mTracks == null || def.mTracks.Length == 0)
			{
				MarkSnapshotFailed(theRequest, "animation not found: " + theRequest.AnimationId);
				return;
			}

			MemoryImage mem = null;
			Image frame = null;
			bool rendered = false;
			Reanimation anim = null;
			Graphics g = null;
			GraphicsDevice device = GraphicsState.mGraphicsDeviceManager.GraphicsDevice;
			RenderTargetBinding[] oldBindings = null;
			RenderTarget2D oldTarget = null;
			Viewport oldViewport = default(Viewport);
			Rectangle oldScissor = default(Rectangle);
			RasterizerState oldRaster = null;
			BlendState oldBlend = null;
			try
			{
				oldBindings = device.GetRenderTargets();
				oldTarget = oldBindings != null && oldBindings.Length > 0 ? oldBindings[0].RenderTarget as RenderTarget2D : null;
				oldViewport = device.Viewport;
				oldScissor = device.ScissorRectangle;
				oldRaster = device.RasterizerState;
				oldBlend = device.BlendState;

				anim = Reanimation.GetNewReanimation();
				if (original != ReanimationType.REANIM_NONE) anim.ReanimationInitializeType(SnapshotOriginX, SnapshotOriginY, original);
				else
				{
					// 预览只是在绘制管线里借用原生轨道；DrawTrack 会按 mReanimationType 索引参数表，不能让它是 REANIM_NONE(-1)。
					anim.mReanimationType = (ReanimationType)0;
					anim.ReanimationInitializeMod(SnapshotOriginX, SnapshotOriginY, def, token);
				}
				string track = ChooseSnapshotTrack(anim, def, original, theRequest.Track);
				float rate = def.mFPS > 0.01f && !float.IsNaN(def.mFPS) && !float.IsInfinity(def.mFPS) ? def.mFPS : 12f;
				if (!string.IsNullOrEmpty(track)) anim.PlayReanim(track, ReanimLoopType.REANIM_LOOP, 0, rate);
				anim.mAnimRate = rate;
				if (theRequest.Time > 0f && anim.mFrameCount > 0)
				{
					float t = theRequest.Time * rate / (float)anim.mFrameCount;
					if (t > 1f) t = 1f;
					anim.mAnimTime = t;
				}

				mem = new MemoryImage();
				mem.Create(SnapshotCanvasWidth, SnapshotCanvasHeight);
				g = Graphics.GetNew(mem);
				// PrimitiveBatch 按 800x480 虚拟坐标投影；把 Viewport 限制在与虚拟画布同尺寸的区域内（RT 为 2 的幂次 1024x512）。
				device.Viewport = new Viewport(0, 0, SnapshotCanvasWidth, SnapshotCanvasHeight);
				g.mClipRect = new TRect(0, 0, SnapshotCanvasWidth, SnapshotCanvasHeight);
				g.Clear(new Color(0, 0, 0, 0));
				g.SetColorizeImages(false);
				anim.Draw(g, false);
				if (Graphics.gPrimitiveBatch.HasBegun) Graphics.gPrimitiveBatch.End();
				rendered = true;
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("SeedPacketStyle", "avatar snapshot render failed (" + theRequest.AnimationId + "): " + ex.Message);
			}
			finally
			{
				if (g != null) { try { g.PrepareForReuse(); } catch { } }
				try
				{
					device.SetRenderTarget(oldTarget);
					device.Viewport = oldViewport;
					device.ScissorRectangle = oldScissor;
					if (oldRaster != null) device.RasterizerState = oldRaster;
					if (oldBlend != null) device.BlendState = oldBlend;
				}
				catch { }
				if (anim != null)
				{
					try { anim.ReanimationDie(); } catch { }
					try { anim.PrepareForReuse(); } catch { }
				}
			}
			if (!rendered || mem == null)
			{
				try { if (mem != null) mem.Dispose(); } catch { }
				MarkSnapshotFailed(theRequest, "render failed");
				return;
			}

			try
			{
				int texW = mem.Texture.Width;
				int texH = mem.Texture.Height;
				int scanW = Math.Min(SnapshotCanvasWidth, texW);
				int scanH = Math.Min(SnapshotCanvasHeight, texH);
				Color[] pixels = null;
				try
				{
					pixels = new Color[texW * texH];
					mem.Texture.GetData<Color>(pixels);
				}
				catch { pixels = null; }

				int minX = scanW, minY = scanH, maxX = -1, maxY = -1;
				if (pixels != null)
				{
					for (int y = 0; y < scanH; y++)
					{
						int row = y * texW;
						for (int x = 0; x < scanW; x++)
						{
							if (pixels[row + x].A > 8)
							{
								if (x < minX) minX = x;
								if (x > maxX) maxX = x;
								if (y < minY) minY = y;
								if (y > maxY) maxY = y;
							}
						}
					}
				}
				else
				{
					// 读回失败（个别平台不支持 RenderTarget.GetData）时退回整张虚拟画布。
					minX = 0; minY = 0; maxX = scanW - 1; maxY = scanH - 1;
				}
				if (maxX < minX || maxY < minY)
				{
					MarkSnapshotFailed(theRequest, "animation frame rendered empty");
					return;
				}
				int w = maxX - minX + 1, h = maxY - minY + 1;
				Color[] crop = new Color[w * h];
				if (pixels != null)
				{
					for (int y = 0; y < h; y++)
					{
						int srcRow = (minY + y) * texW + minX;
						int dstRow = y * w;
						for (int x = 0; x < w; x++) crop[dstRow + x] = pixels[srcRow + x];
					}
				}
				Texture2D tex = new Texture2D(device, w, h, false, SurfaceFormat.Color);
				tex.SetData(crop);
				frame = new Image(tex);
			}
			catch (Exception ex)
			{
				MarkSnapshotFailed(theRequest, ex.Message);
				frame = null;
			}
			finally
			{
				try { mem.Dispose(); } catch { }
			}
			if (frame == null) return;

			bool stored = false;
			lock (sSnapshotLock)
			{
				SnapshotEntry e;
				if (sSnapshots.TryGetValue(theRequest.Key, out e) && ReferenceEquals(e, theRequest.Entry))
				{
					e.Frame = frame;
					e.Failed = false;
					stored = true;
				}
			}
			if (!stored)
			{
				try { frame.Dispose(); } catch { }
			}
		}

	}
}
