using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>声明式动画轨道规则：定义级默认（刷出/种植/变形/读档恢复时施加），匹配大小写不敏感的精确轨道名或前缀。</summary>
	public sealed class ModTrackRule
	{
		public string TrackName;
		public string TrackPrefix;
		public bool? Hide;
		public int? RenderGroup;
		public string ImageOverrideId;
		public ReanimLoopType? PlayLoopType;
		public int? BlendTicks;
		public float? AnimRate;
		public bool HasTrackColor;
		public int TrackColorR = 255, TrackColorG = 255, TrackColorB = 255;
	}

	/// <summary>通用重动画轨道控制门面（僵尸/植物/子弹附件及其自有 Reanimation）；全部入参仅 public 类型。写操作失败返回 false 并记录日志，查询类失败返回 false、0、null 或空数组等安全默认值。</summary>
	public static class ModAnimTrackApi
	{
		private sealed class TrackRef
		{
			internal Reanimation Anim;
			internal ReanimatorTrackInstance Instance;
			internal string Name;
			internal int Index;
		}

		private static readonly object sImageMapLock = new object();
		private static readonly Dictionary<Image, string> sImageToArtId = new Dictionary<Image, string>();
		private static readonly Dictionary<Image, int> sImageLeaseCounts = new Dictionary<Image, int>();

		private static void Fail(string method, object entity, string track, string reason)
		{
			string e = entity != null ? entity.GetType().Name : "null";
			ModDiagnostics.Log("AnimTrack", method + " 失败: entity=" + e + " track='" + (track ?? string.Empty) + "' reason=" + reason);
		}

		private static void AddAnimation(List<Reanimation> list, HashSet<Reanimation> seen, Reanimation anim)
		{
			if (anim == null || anim.mDead || anim.mDefinition == null) return;
			if (!seen.Add(anim)) return;
			list.Add(anim);
			// 附件链：父重动画轨道挂接的 Reanimation 递归加入（避免循环引用）。
			try
			{
				if (anim.mTrackInstances == null) return;
				int count = Math.Min((int)anim.mDefinition.mTrackCount, anim.mTrackInstances.Length);
				for (int i = 0; i < count; i++)
				{
					ReanimatorTrackInstance ti = anim.mTrackInstances[i];
					if (ti == null || ti.mAttachmentID == null) continue;
					if (EffectSystem.gEffectSystem == null) continue;
					Reanimation child = GlobalMembersAttachment.FindReanimAttachment(ti.mAttachmentID);
					if (child != null) AddAnimation(list, seen, child);
				}
			}
			catch { }
		}

		private static List<Reanimation> ResolveReanimations(object entity)
		{
			List<Reanimation> list = new List<Reanimation>();
			HashSet<Reanimation> seen = new HashSet<Reanimation>();
			if (entity == null) return list;
			try
			{
				Zombie z = entity as Zombie;
				if (z != null)
				{
					AddAnimation(list, seen, z.mBodyReanimID);
					AddAnimation(list, seen, z.mSpecialHeadReanimID);
					AddAnimation(list, seen, z.mMoweredReanimID);
					return list;
				}
				Plant p = entity as Plant;
				if (p != null)
				{
					AddAnimation(list, seen, p.mBodyReanimID);
					AddAnimation(list, seen, p.mHeadReanimID);
					AddAnimation(list, seen, p.mHeadReanimID2);
					AddAnimation(list, seen, p.mHeadReanimID3);
					AddAnimation(list, seen, p.mBlinkReanimID);
					AddAnimation(list, seen, p.mLightReanimID);
					AddAnimation(list, seen, p.mSleepingReanimID);
					return list;
				}
				Projectile pr = entity as Projectile;
				if (pr != null)
				{
					if (pr.mAttachmentID != null && EffectSystem.gEffectSystem != null)
					{
						Reanimation child = GlobalMembersAttachment.FindReanimAttachment(pr.mAttachmentID);
						if (child != null) AddAnimation(list, seen, child);
					}
					return list;
				}
				Reanimation direct = entity as Reanimation;
				if (direct != null) AddAnimation(list, seen, direct);
			}
			catch (Exception ex) { ModDiagnostics.Log("AnimTrack", "ResolveReanimations 异常: " + ex.Message); }
			return list;
		}

		private static bool TrackMatches(string name, string lowerExact, string lowerPrefix)
		{
			if (name == null) return false;
			if (!string.IsNullOrEmpty(lowerExact)) return string.Equals(name, lowerExact, StringComparison.OrdinalIgnoreCase);
			return !string.IsNullOrEmpty(lowerPrefix) && name.StartsWith(lowerPrefix, StringComparison.OrdinalIgnoreCase);
		}

		private static bool TryFindTrack(List<Reanimation> anims, string trackName, out TrackRef hit)
		{
			hit = null;
			if (anims == null || string.IsNullOrEmpty(trackName)) return false;
			for (int a = 0; a < anims.Count; a++)
			{
				Reanimation anim = anims[a];
				if (anim == null || anim.mDefinition == null || anim.mDefinition.mTracks == null || anim.mTrackInstances == null) continue;
				int count = Math.Min((int)anim.mDefinition.mTrackCount, Math.Min(anim.mDefinition.mTracks.Length, anim.mTrackInstances.Length));
				for (int i = 0; i < count; i++)
				{
					ReanimatorTrack t = anim.mDefinition.mTracks[i];
					ReanimatorTrackInstance ti = anim.mTrackInstances[i];
					if (t == null || ti == null || !string.Equals(t.mName, trackName, StringComparison.OrdinalIgnoreCase)) continue;
					hit = new TrackRef { Anim = anim, Instance = ti, Name = t.mName, Index = i };
					return true;
				}
			}
			return false;
		}

		private static List<TrackRef> FindTracks(List<Reanimation> anims, string exact, string prefix)
		{
			List<TrackRef> list = new List<TrackRef>();
			for (int a = 0; a < anims.Count; a++)
			{
				Reanimation anim = anims[a];
				if (anim == null || anim.mDefinition == null || anim.mDefinition.mTracks == null || anim.mTrackInstances == null) continue;
				int count = Math.Min((int)anim.mDefinition.mTrackCount, Math.Min(anim.mDefinition.mTracks.Length, anim.mTrackInstances.Length));
				for (int i = 0; i < count; i++)
				{
					ReanimatorTrack t = anim.mDefinition.mTracks[i];
					ReanimatorTrackInstance ti = anim.mTrackInstances[i];
					if (t == null || ti == null || !TrackMatches(t.mName, exact, prefix)) continue;
					list.Add(new TrackRef { Anim = anim, Instance = ti, Name = t.mName, Index = i });
				}
			}
			return list;
		}

		// ---- 查询 ----
		public static bool TrackExists(object entity, string trackName)
		{
			try
			{
				TrackRef hit;
				return TryFindTrack(ResolveReanimations(entity), trackName, out hit);
			}
			catch (Exception ex) { Fail("TrackExists", entity, trackName, ex.Message); return false; }
		}

		public static bool IsTrackShowing(object entity, string trackName)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) return false;
				return hit.Instance.mRenderGroup != TodLibConstants.RENDER_GROUP_HIDDEN;
			}
			catch (Exception ex) { Fail("IsTrackShowing", entity, trackName, ex.Message); return false; }
		}

		public static int GetTrackRenderGroup(object entity, string trackName)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) return -1;
				return hit.Instance.mRenderGroup;
			}
			catch (Exception ex) { Fail("GetTrackRenderGroup", entity, trackName, ex.Message); return -1; }
		}

		// ---- 显隐 ----
		public static bool ShowTrack(object entity, string trackName) { return SetTrackRenderGroup(entity, trackName, 0); }
		public static bool HideTrack(object entity, string trackName) { return SetTrackRenderGroup(entity, trackName, TodLibConstants.RENDER_GROUP_HIDDEN); }
		public static bool ShowTrackPrefix(object entity, string trackPrefix) { return SetTrackRenderGroupPrefix(entity, trackPrefix, 0); }
		public static bool HideTrackPrefix(object entity, string trackPrefix) { return SetTrackRenderGroupPrefix(entity, trackPrefix, TodLibConstants.RENDER_GROUP_HIDDEN); }

		public static bool ShowOnlyTrack(object entity, string trackName)
		{
			try
			{
				List<Reanimation> anims = ResolveReanimations(entity);
				TrackRef hit;
				if (!TryFindTrack(anims, trackName, out hit)) { Fail("ShowOnlyTrack", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				if (hit.Anim.mTrackInstances != null)
				{
					int count = Math.Min((int)hit.Anim.mDefinition.mTrackCount, hit.Anim.mTrackInstances.Length);
					for (int i = 0; i < count; i++) if (hit.Anim.mTrackInstances[i] != null) hit.Anim.mTrackInstances[i].mRenderGroup = TodLibConstants.RENDER_GROUP_HIDDEN;
				}
				hit.Instance.mRenderGroup = 0;
				return true;
			}
			catch (Exception ex) { Fail("ShowOnlyTrack", entity, trackName, ex.Message); return false; }
		}

		// ---- 分层 ----
		public static bool SetTrackRenderGroup(object entity, string trackName, int renderGroup)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) { Fail("SetTrackRenderGroup", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				hit.Instance.mRenderGroup = renderGroup;
				return true;
			}
			catch (Exception ex) { Fail("SetTrackRenderGroup", entity, trackName, ex.Message); return false; }
		}

		public static bool SetTrackRenderGroupPrefix(object entity, string trackPrefix, int renderGroup)
		{
			try
			{
				if (string.IsNullOrEmpty(trackPrefix)) { Fail("SetTrackRenderGroupPrefix", entity, trackPrefix, "前缀为空"); return false; }
				List<TrackRef> hits = FindTracks(ResolveReanimations(entity), null, trackPrefix);
				if (hits.Count == 0) { Fail("SetTrackRenderGroupPrefix", entity, trackPrefix, "轨道不存在/实体无重动画"); return false; }
				for (int i = 0; i < hits.Count; i++) hits[i].Instance.mRenderGroup = renderGroup;
				return true;
			}
			catch (Exception ex) { Fail("SetTrackRenderGroupPrefix", entity, trackPrefix, ex.Message); return false; }
		}

		// ---- 图像更换 ----
		internal static void ReleaseTrackLease(ReanimatorTrackInstance instance)
		{
			if (instance == null || instance.mModLeasedImage == null) return;
			Image leased = instance.mModLeasedImage;
			instance.mModLeasedImage = null;
			lock (sImageMapLock)
			{
				int count;
				if (sImageLeaseCounts.TryGetValue(leased, out count))
				{
					if (count <= 1) { sImageLeaseCounts.Remove(leased); sImageToArtId.Remove(leased); }
					else sImageLeaseCounts[leased] = count - 1;
				}
			}
			try { ModArtRegistry.ReleaseParticleImage(leased); } catch { }
		}
		private static void TrackLease(ReanimatorTrackInstance instance, Image leased, string artId)
		{
			if (instance == null || leased == null) return;
			instance.mModLeasedImage = leased;
			lock (sImageMapLock)
			{
				int count; sImageLeaseCounts.TryGetValue(leased, out count); sImageLeaseCounts[leased] = count + 1;
				if (!string.IsNullOrEmpty(artId)) sImageToArtId[leased] = artId;
			}
		}
		private static Image ResolveTrackImage(string artId, out string resolvedId, out bool isModArt, out string reason)
		{
			resolvedId = null; isModArt = false; reason = null;
			string id = (artId ?? string.Empty).Trim();
			if (id.Length == 0) { reason = "美术Id为空"; return null; }
			try
			{
				ModArtDefinition def;
				if (ModArtRegistry.TryGetArtById(id, out def) && def != null)
				{
					Image img = ModArtRegistry.AcquireParticleImage(def.NamespacedId);
					if (img != null) { resolvedId = def.NamespacedId; isModArt = true; return img; }
					reason = "MOD美术图像未加载";
				}
				if (id.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase))
				{
					int atlasId = AtlasResources.GetAtlasIdByStringId(id);
					Image atlasImage = AtlasResources.GetImageInAtlasById(atlasId);
					if (atlasImage != null) { resolvedId = id; return atlasImage; }
				}
			}
			catch (Exception ex) { reason = ex.Message; return null; }
			reason = reason ?? "美术Id未解析";
			return null;
		}

		public static bool SetTrackImageOverride(object entity, string trackName, string artId)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) { Fail("SetTrackImageOverride", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				if (string.IsNullOrEmpty(artId))
				{
					// 反查映射由释放租约统一递减计数，仅在最后一份租约释放后移除，避免清一条轨道影响同图的其他轨道。
					hit.Instance.mImageOverride = null;
					ReleaseTrackLease(hit.Instance);
					return true;
				}
				string resolved; bool isModArt; string reason;
				Image image = ResolveTrackImage(artId, out resolved, out isModArt, out reason);
				if (image == null) { Fail("SetTrackImageOverride", entity, trackName, reason); return false; }
				ReleaseTrackLease(hit.Instance);
				hit.Instance.mImageOverride = image;
				if (isModArt)
				{
					TrackLease(hit.Instance, image, resolved);
				}
				return true;
			}
			catch (Exception ex) { Fail("SetTrackImageOverride", entity, trackName, ex.Message); return false; }
		}

		public static string GetTrackImageOverride(object entity, string trackName)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit) || hit.Instance.mImageOverride == null) return null;
				string id;
				lock (sImageMapLock) return sImageToArtId.TryGetValue(hit.Instance.mImageOverride, out id) ? id : null;
			}
			catch (Exception ex) { Fail("GetTrackImageOverride", entity, trackName, ex.Message); return null; }
		}

		// ---- 播放控制 ----
		public static bool PlayTrackAnimation(object entity, string trackName, ReanimLoopType loopType, int blendTicks = 0, float animRate = 0f)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) { Fail("PlayTrackAnimation", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				if (float.IsNaN(animRate) || float.IsInfinity(animRate)) { Fail("PlayTrackAnimation", entity, trackName, "AnimRate非法"); return false; }
				byte blend = (byte)Math.Max(0, Math.Min(255, blendTicks));
				hit.Anim.PlayReanim(hit.Name, loopType, blend, animRate <= 0f ? 0f : animRate);
				return true;
			}
			catch (Exception ex) { Fail("PlayTrackAnimation", entity, trackName, ex.Message); return false; }
		}

		public static bool SetTrackFrames(object entity, string trackName)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) { Fail("SetTrackFrames", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				hit.Anim.SetFramesForLayer(hit.Name);
				return true;
			}
			catch (Exception ex) { Fail("SetTrackFrames", entity, trackName, ex.Message); return false; }
		}

		public static bool SetTrackTruncateDisappearingFrames(object entity, string trackName, bool truncate)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) { Fail("SetTrackTruncateDisappearingFrames", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				hit.Instance.mTruncateDisappearingFrames = truncate;
				return true;
			}
			catch (Exception ex) { Fail("SetTrackTruncateDisappearingFrames", entity, trackName, ex.Message); return false; }
		}

		/// <summary>设置单个主体轨道是否忽略本次绘制裁剪（原版泳池僵尸的救生圈/白浪即用该机制盖在水面之上）。
		/// 只改轨道实例的 mIgnoreClipRect；不会关闭僵尸主体的 mUsesClipping，也不修改重动画定义或存档。</summary>
		public static bool SetTrackIgnoreClipRect(object entity, string trackName, bool ignore)
		{
			try
			{
				Reanimation anim = ResolvePrimaryReanimation(entity);
				TrackRef hit;
				if (anim == null || string.IsNullOrEmpty(trackName)) return false;
				if (!TryFindTrack(new List<Reanimation> { anim }, trackName, out hit) || hit == null || hit.Instance == null) return false;
				hit.Instance.mIgnoreClipRect = ignore;
				return true;
			}
			catch (Exception ex) { Fail("SetTrackIgnoreClipRect", entity, trackName, ex.Message); return false; }
		}

		public static bool SetAnimRate(object entity, float animRate)
		{
			try
			{
				if (float.IsNaN(animRate) || float.IsInfinity(animRate)) { Fail("SetAnimRate", entity, null, "AnimRate非法"); return false; }
				List<Reanimation> anims = ResolveReanimations(entity);
				if (anims.Count == 0) { Fail("SetAnimRate", entity, null, "实体无重动画"); return false; }
				for (int i = 0; i < anims.Count; i++) anims[i].mAnimRate = animRate;
				return true;
			}
			catch (Exception ex) { Fail("SetAnimRate", entity, null, ex.Message); return false; }
		}

		public static bool SetLoopType(object entity, ReanimLoopType loopType)
		{
			try
			{
				List<Reanimation> anims = ResolveReanimations(entity);
				if (anims.Count == 0) { Fail("SetLoopType", entity, null, "实体无重动画"); return false; }
				for (int i = 0; i < anims.Count; i++) anims[i].mLoopType = loopType;
				return true;
			}
			catch (Exception ex) { Fail("SetLoopType", entity, null, ex.Message); return false; }
		}

		// ---- 颜色通道 ----
		private static SexyColor ClampColor(SexyColor c)
		{
			return new SexyColor(Math.Max(0, Math.Min(255, c.mRed)), Math.Max(0, Math.Min(255, c.mGreen)), Math.Max(0, Math.Min(255, c.mBlue)), Math.Max(0, Math.Min(255, c.mAlpha)), false);
		}

		public static bool SetTrackColor(object entity, string trackName, SexyColor color)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(entity), trackName, out hit)) { Fail("SetTrackColor", entity, trackName, "轨道不存在/实体无重动画"); return false; }
				hit.Instance.mTrackColor = ClampColor(color);
				return true;
			}
			catch (Exception ex) { Fail("SetTrackColor", entity, trackName, ex.Message); return false; }
		}

		public static bool SetColorOverride(object entity, SexyColor color)
		{
			try
			{
				List<Reanimation> anims = ResolveReanimations(entity);
				if (anims.Count == 0) { Fail("SetColorOverride", entity, null, "实体无重动画"); return false; }
				SexyColor c = ClampColor(color);
				for (int i = 0; i < anims.Count; i++)
				{
					anims[i].mColorOverride = c;
					anims[i].PropogateColorToAttachments();
				}
				return true;
			}
			catch (Exception ex) { Fail("SetColorOverride", entity, null, ex.Message); return false; }
		}

		// ---- 附件 ----
		private static bool TryGetPrimaryReanimation(object entity, out Reanimation anim)
		{
			anim = null;
			try
			{
				Reanimation direct = entity as Reanimation;
				if (direct != null) { anim = direct; return true; }
				Zombie z = entity as Zombie;
				if (z != null) { anim = z.mBodyReanimID; return true; }
				Plant p = entity as Plant;
				if (p != null) { anim = p.mBodyReanimID; return true; }
				Projectile pr = entity as Projectile;
				if (pr != null)
				{
					if (pr.mAttachmentID != null && EffectSystem.gEffectSystem != null) anim = GlobalMembersAttachment.FindReanimAttachment(pr.mAttachmentID);
					return true;
				}
			}
			catch { }
			return false;
		}

		/// <summary>列出实体当前所有重动画（主体/特殊头/附件链）的轨道名（去重，保留首次出现顺序）。</summary>
		public static string[] GetTrackNames(object entity)
		{
			List<string> names = new List<string>();
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			try
			{
				foreach (Reanimation anim in ResolveReanimations(entity))
				{
					if (anim == null || anim.mDefinition == null || anim.mDefinition.mTracks == null) continue;
					int count = Math.Min((int)anim.mDefinition.mTrackCount, anim.mDefinition.mTracks.Length);
					for (int i = 0; i < count; i++)
					{
						string name = anim.mDefinition.mTracks[i] != null ? anim.mDefinition.mTracks[i].mName : null;
						if (!string.IsNullOrEmpty(name) && seen.Add(name)) names.Add(name);
					}
				}
			}
			catch { }
			return names.ToArray();
		}

		/// <summary>取得实体的主体重动画：僵尸/植物取身体重动画，子弹取挂接的重动画附件，Reanimation 实例返回自身；无法取得时返回 null。</summary>
		private static Reanimation ResolvePrimaryReanimation(object entity)
		{
			if (entity == null) return null;
			try
			{
				Zombie z = entity as Zombie;
				if (z != null) return z.mApp != null ? z.mApp.ReanimationTryToGet(z.mBodyReanimID) : null;
				Plant p = entity as Plant;
				if (p != null) return p.mApp != null ? p.mApp.ReanimationTryToGet(p.mBodyReanimID) : null;
				Projectile pr = entity as Projectile;
				if (pr != null && pr.mAttachmentID != null && EffectSystem.gEffectSystem != null) return GlobalMembersAttachment.FindReanimAttachment(pr.mAttachmentID);
				return entity as Reanimation;
			}
			catch { return null; }
		}

		/// <summary>列出实体主体重动画（不含附件）的全部轨道名，用于可视化选择身体各部位。</summary>
		public static string[] GetPrimaryTrackNames(object entity)
		{
			List<string> names = new List<string>();
			try
			{
				Reanimation anim = ResolvePrimaryReanimation(entity);
				if (anim == null || anim.mDefinition == null || anim.mDefinition.mTracks == null) return names.ToArray();
				int count = Math.Min((int)anim.mDefinition.mTrackCount, anim.mDefinition.mTracks.Length);
				for (int i = 0; i < count; i++)
				{
					ReanimatorTrack t = anim.mDefinition.mTracks[i];
					if (t != null && !string.IsNullOrEmpty(t.mName)) names.Add(t.mName);
				}
			}
			catch { }
			return names.ToArray();
		}

		/// <summary>
		/// 运行时修改主体重动画单个轨道的局部变换（偏移像素、旋转角度、缩放倍率），只影响该部位；不修改重动画定义/存档，对象池复用时自动清空。
		/// 供可视化部件调节器调整身体、手臂、腿、防具等非附件部位；附件整体仍用 ModEntityAnimationApi.SetAttachmentTransform。
		/// </summary>
		public static bool SetPrimaryTrackTransform(object entity, string trackName, float offsetX, float offsetY, float rotationDegrees = 0f, float scaleX = 1f, float scaleY = 1f)
		{
			try
			{
				Reanimation anim = ResolvePrimaryReanimation(entity);
				TrackRef hit;
				if (anim == null || string.IsNullOrEmpty(trackName)) return false;
				if (!TryFindTrack(new List<Reanimation> { anim }, trackName, out hit) || hit == null || hit.Instance == null) return false;
				hit.Instance.mModOffsetX = float.IsNaN(offsetX) || float.IsInfinity(offsetX) ? 0f : offsetX;
				hit.Instance.mModOffsetY = float.IsNaN(offsetY) || float.IsInfinity(offsetY) ? 0f : offsetY;
				hit.Instance.mModRotationDegrees = float.IsNaN(rotationDegrees) || float.IsInfinity(rotationDegrees) ? 0f : rotationDegrees;
				hit.Instance.mModScaleX = float.IsNaN(scaleX) || float.IsInfinity(scaleX) || Math.Abs(scaleX) < 0.0001f ? 1f : scaleX;
				hit.Instance.mModScaleY = float.IsNaN(scaleY) || float.IsInfinity(scaleY) || Math.Abs(scaleY) < 0.0001f ? 1f : scaleY;
				hit.Instance.mModHasTransformOverride = true;
				return true;
			}
			catch (Exception ex) { Fail("SetPrimaryTrackTransform", entity, trackName, ex.Message); return false; }
		}

		private sealed class PartHighlightState
		{
			public bool Active;
			public Reanimation Primary;
			public int[] Groups;
			public SexyColor[] Colors;
			public string AttachmentParentTrack;
			public bool HasAttachmentSnapshot;
			public SexyColor AttachmentOldColor;
		}
		private static readonly ConditionalWeakTable<Reanimation, PartHighlightState> sPartHighlights = new ConditionalWeakTable<Reanimation, PartHighlightState>();
		internal static void ForgetParentHighlight(Reanimation parent) { if (parent != null) { try { sPartHighlights.Remove(parent); } catch { } } }

		internal static bool IsPartHighlightActive(object entity)
		{
			try
			{
				Reanimation primary = ResolvePrimaryReanimation(entity);
				PartHighlightState st;
				return primary != null && sPartHighlights.TryGetValue(primary, out st) && st != null && st.Active;
			}
			catch { return false; }
		}

		private static void EndPartHighlightInternal(object entity, Reanimation primary, PartHighlightState st)
		{
			if (st == null || !st.Active) return;
			if (primary != null && primary.mTrackInstances != null && st.Groups != null && st.Colors != null)
			{
				int count = Math.Min(st.Groups.Length, Math.Min(primary.mTrackInstances.Length, st.Colors.Length));
				for (int i = 0; i < count; i++)
				{
					ReanimatorTrackInstance ti = primary.mTrackInstances[i];
					if (ti == null) continue;
					ti.mRenderGroup = st.Groups[i];
					ti.mTrackColor = st.Colors[i];
				}
			}
			if (st.HasAttachmentSnapshot && !string.IsNullOrEmpty(st.AttachmentParentTrack))
			{
				// 高亮是临时覆盖：结束时移除临时色，绝不能写回持久颜色表，否则父动画后续变色永远被旧色覆盖。
				try { ModEntityAnimationApi.ClearAttachmentTemporaryColor(entity, st.AttachmentParentTrack); } catch { }
			}
			st.Active = false; st.HasAttachmentSnapshot = false; st.AttachmentParentTrack = null;
		}

		/// <summary>结束部件隔离高亮并恢复全部主体轨道渲染组/轨道色与附件颜色。</summary>
		public static void EndPartHighlight(object entity)
		{
			try
			{
				Reanimation primary = ResolvePrimaryReanimation(entity);
				PartHighlightState st;
				if (primary != null && sPartHighlights.TryGetValue(primary, out st)) EndPartHighlightInternal(entity, primary, st);
			}
			catch { }
		}

		/// <summary>
		/// 显眼部件高亮：临时把其它所有主体轨道渲染组设为隐藏，只保留选中部位可见，并用高亮色（如亮品红）着色；
		/// isAttachmentPart=true 时 partName 为附件挂点轨道名（整体附件如植物头），否则为primary重动画中的单个身体轨道名。
		/// 可反复调用：对同一主体再次调用会先恢复上一次高亮再应用新状态。必须调用 EndPartHighlight 恢复（通常由工具3秒计时器自动恢复）。
		/// </summary>
		public static bool BeginPartHighlight(object entity, string partName, bool isAttachmentPart, SexyColor color)
		{
			try
			{
				Reanimation primary = ResolvePrimaryReanimation(entity);
				if (primary == null || primary.mDefinition == null || primary.mTrackInstances == null || string.IsNullOrWhiteSpace(partName)) return false;
				PartHighlightState old;
				if (sPartHighlights.TryGetValue(primary, out old)) EndPartHighlightInternal(entity, primary, old);
				int trackCount = primary.mTrackInstances.Length;
				PartHighlightState st = new PartHighlightState { Active = true, Primary = primary, Groups = new int[trackCount], Colors = new SexyColor[trackCount] };
				for (int i = 0; i < trackCount; i++)
				{
					ReanimatorTrackInstance ti = primary.mTrackInstances[i];
					if (ti == null) continue;
					st.Groups[i] = ti.mRenderGroup;
					st.Colors[i] = ti.mTrackColor;
				}
				if (isAttachmentPart)
				{
					if (!primary.TrackExists(partName)) return false;
					int pidx = primary.FindTrackIndex(partName);
					ReanimatorTrackInstance pti = primary.mTrackInstances[pidx];
					if (pti == null || pti.mAttachmentID == null) return false;
					Reanimation child = GlobalMembersAttachment.FindReanimAttachment(pti.mAttachmentID);
					if (child == null) return false;
					st.HasAttachmentSnapshot = true;
					st.AttachmentParentTrack = partName;
					st.AttachmentOldColor = child.mColorOverride;
					for (int i = 0; i < trackCount; i++)
					{
						ReanimatorTrackInstance ti = primary.mTrackInstances[i];
						if (ti == null) continue;
						if (i == pidx) { if (ti.mRenderGroup == TodLibConstants.RENDER_GROUP_HIDDEN) ti.mRenderGroup = 0; }
						else ti.mRenderGroup = TodLibConstants.RENDER_GROUP_HIDDEN;
					}
					ModEntityAnimationApi.SetAttachmentTemporaryColor(entity, partName, color);
				}
				else
				{
					TrackRef hit;
					if (!TryFindTrack(new List<Reanimation> { primary }, partName, out hit) || hit == null || hit.Instance == null) return false;
					int idx = hit.Index;
					for (int i = 0; i < trackCount; i++)
					{
						ReanimatorTrackInstance ti = primary.mTrackInstances[i];
						if (ti == null) continue;
						if (i == idx) { ti.mRenderGroup = st.Groups[i] == TodLibConstants.RENDER_GROUP_HIDDEN ? 0 : st.Groups[i]; ti.mTrackColor = ClampColor(color); }
						else ti.mRenderGroup = TodLibConstants.RENDER_GROUP_HIDDEN;
					}
				}
				sPartHighlights.Remove(primary);
				sPartHighlights.Add(primary, st);
				return true;
			}
			catch (Exception ex) { Fail("BeginPartHighlight", entity, partName, ex.Message); return false; }
		}

		/// <summary>清除主体单个轨道的运行时变换调节，恢复原动画姿态。</summary>
		public static bool ResetPrimaryTrackTransform(object entity, string trackName)
		{
			try
			{
				Reanimation anim = ResolvePrimaryReanimation(entity);
				TrackRef hit;
				if (anim == null || string.IsNullOrEmpty(trackName)) return false;
				if (!TryFindTrack(new List<Reanimation> { anim }, trackName, out hit) || hit == null || hit.Instance == null) return false;
				hit.Instance.mModHasTransformOverride = false;
				hit.Instance.mModOffsetX = 0f; hit.Instance.mModOffsetY = 0f; hit.Instance.mModRotationDegrees = 0f; hit.Instance.mModScaleX = 1f; hit.Instance.mModScaleY = 1f;
				return true;
			}
			catch (Exception ex) { Fail("ResetPrimaryTrackTransform", entity, trackName, ex.Message); return false; }
		}

		/// <summary>按动画 Id 查询其定义的全部轨道名：支持 MOD 重动画 Id（当前 Owner 的本地 Id 或 owner:local）及原版 ReanimationType 名（如 REANIM_SNOWPEA）；无效 Id 返回空数组。</summary>
		public static string[] GetAnimationTrackNames(string animationId)
		{
			List<string> names = new List<string>();
			try
			{
				ReanimatorDefinition def; ReanimationType original; long token; string canonical; ModReanimRegistry.Entry entry;
				string owner = ModContext.CurrentOwnerId;
				if (!ModEntityAnimationApi.TryResolveAnimation(animationId, owner, out def, out original, out token, out canonical, out entry)) return names.ToArray();
				if (def == null || def.mTracks == null) return names.ToArray();
				int count = Math.Min((int)def.mTrackCount, def.mTracks.Length);
				for (int i = 0; i < count; i++)
				{
					string name = def.mTracks[i] != null ? def.mTracks[i].mName : null;
					if (!string.IsNullOrEmpty(name)) names.Add(name);
				}
			}
			catch { }
			return names.ToArray();
		}

		public static bool AttachReanimToTrack(object parentEntity, string trackName, object childEntity, int dx = 0, int dy = 0)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(parentEntity), trackName, out hit)) { Fail("AttachReanimToTrack", parentEntity, trackName, "父轨道不存在/无重动画"); return false; }
				if (hit.Instance.mAttachmentID != null) { Fail("AttachReanimToTrack", parentEntity, trackName, "轨道已有附件"); return false; }
				if (EffectSystem.gEffectSystem == null) { Fail("AttachReanimToTrack", parentEntity, trackName, "效果系统未初始化"); return false; }
				Reanimation child;
				if (!TryGetPrimaryReanimation(childEntity, out child) || child == null || child.mDead) { Fail("AttachReanimToTrack", parentEntity, trackName, "子实体无可用重动画"); return false; }
				if (child.mIsAttachment || ReferenceEquals(child, hit.Anim)) { Fail("AttachReanimToTrack", parentEntity, trackName, "子重动画已是附件/与父相同"); return false; }
				GlobalMembersAttachment.AttachReanim(ref hit.Instance.mAttachmentID, child, dx, dy);
				return hit.Instance.mAttachmentID != null;
			}
			catch (Exception ex) { Fail("AttachReanimToTrack", parentEntity, trackName, ex.Message); return false; }
		}

		public static bool DetachReanimFromTrack(object parentEntity, string trackName)
		{
			try
			{
				TrackRef hit;
				if (!TryFindTrack(ResolveReanimations(parentEntity), trackName, out hit) || hit.Instance.mAttachmentID == null) { Fail("DetachReanimFromTrack", parentEntity, trackName, "轨道无附件/不存在"); return false; }
				if (EffectSystem.gEffectSystem == null) { Fail("DetachReanimFromTrack", parentEntity, trackName, "效果系统未初始化"); return false; }
				Reanimation child = null;
				try { child = GlobalMembersAttachment.FindReanimAttachment(hit.Instance.mAttachmentID); } catch { }
				try { GlobalMembersAttachment.AttachmentDetach(ref hit.Instance.mAttachmentID); }
				catch (Exception ex) { Fail("DetachReanimFromTrack", parentEntity, trackName, ex.Message); }
				finally
				{
					// 兜底：即使底层附件列表不完整导致 Detach 抛异常，也必须断开引用并恢复子动画的附件标记。
					hit.Instance.mAttachmentID = null;
					if (child != null) child.mIsAttachment = false;
				}
				return hit.Instance.mAttachmentID == null && (child == null || !child.mIsAttachment);
			}
			catch (Exception ex) { Fail("DetachReanimFromTrack", parentEntity, trackName, ex.Message); return false; }
		}

		private static bool IsValidRuleMatch(TrackRef tr, ModTrackRule rule)
		{
			if (rule == null || tr == null) return false;
			if (!string.IsNullOrEmpty(rule.TrackName)) return string.Equals(tr.Name, rule.TrackName, StringComparison.OrdinalIgnoreCase);
			return !string.IsNullOrEmpty(rule.TrackPrefix) && tr.Name != null && tr.Name.StartsWith(rule.TrackPrefix, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>对实体全部重动画按序施加定义级 TrackRules；单条失败记日志不中断。</summary>
		internal static void ApplyTrackRules(object entity, List<ModTrackRule> rules)
		{
			if (entity == null || rules == null || rules.Count == 0) return;
			try
			{
				List<Reanimation> anims = ResolveReanimations(entity);
				for (int ri = 0; ri < rules.Count; ri++)
				{
					ModTrackRule rule = rules[ri];
					if (rule == null) continue;
					if (string.IsNullOrEmpty(rule.TrackName) && string.IsNullOrEmpty(rule.TrackPrefix)) { Fail("ApplyTrackRule", entity, rule.TrackName, "TrackName与TrackPrefix均为空"); continue; }
					List<TrackRef> hits = FindTracks(anims, string.IsNullOrEmpty(rule.TrackName) ? null : rule.TrackName, string.IsNullOrEmpty(rule.TrackName) ? rule.TrackPrefix : null);
					if (hits.Count == 0) { Fail("ApplyTrackRule", entity, rule.TrackName ?? rule.TrackPrefix, "轨道不存在"); continue; }
					Image image = null; bool imageIsModArt = false; string imageArtId = null;
					bool imageAssignedToTrack = false;
					if (!string.IsNullOrEmpty(rule.ImageOverrideId))
					{
						string reason;
						image = ResolveTrackImage(rule.ImageOverrideId, out imageArtId, out imageIsModArt, out reason);
						if (image == null) { Fail("ApplyTrackRule", entity, rule.TrackName ?? rule.TrackPrefix, "ImageOverrideId " + reason + ": " + rule.ImageOverrideId); }
					}
					try
					{
					for (int h = 0; h < hits.Count; h++)
					{
						TrackRef tr = hits[h];
						if (rule.RenderGroup.HasValue) tr.Instance.mRenderGroup = rule.RenderGroup.Value;
						else if (rule.Hide.HasValue) tr.Instance.mRenderGroup = rule.Hide.Value ? TodLibConstants.RENDER_GROUP_HIDDEN : 0;
						if (image != null)
						{
							ReleaseTrackLease(tr.Instance);
							Image assigned = image;
							if (imageIsModArt)
							{
								// 第一条轨道接管 Resolve 已取得的租约；后续规则/轨道复用同一 Image 时逐次加租。
								if (h > 0 || imageAssignedToTrack) assigned = ModArtRegistry.AcquireParticleImage(imageArtId);
								if (assigned != null) TrackLease(tr.Instance, assigned, imageArtId);
							}
							tr.Instance.mImageOverride = assigned;
							imageAssignedToTrack = true;
						}
						if (rule.PlayLoopType.HasValue)
						{
							try { tr.Anim.PlayReanim(tr.Name, rule.PlayLoopType.Value, (byte)Math.Max(0, Math.Min(255, rule.BlendTicks ?? 0)), rule.AnimRate.HasValue && rule.AnimRate.Value > 0f ? rule.AnimRate.Value : 0f); }
							catch (Exception ex) { Fail("ApplyTrackRule.Play", entity, tr.Name, ex.Message); }
						}
						if (rule.HasTrackColor) tr.Instance.mTrackColor = ClampColor(new SexyColor(rule.TrackColorR, rule.TrackColorG, rule.TrackColorB));
					}
					}
					finally
					{
						// 解析时已加租；若循环在第一条轨道接管前异常退出，必须归还这份租约。
						if (imageIsModArt && image != null && !imageAssignedToTrack) { try { ModArtRegistry.ReleaseParticleImage(image); } catch { } }
					}
				}
			}
			catch (Exception ex) { ModDiagnostics.Log("AnimTrack", "ApplyTrackRules 异常: " + ex.Message); }
		}
	}
}
