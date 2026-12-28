using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Lawn;
using Microsoft.Xna.Framework;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	/// <summary>
	/// 定义级自定义实体动画绑定：ParentTrack 为空表示替换实体主体重动画（Body）；非空表示把动画作为附件挂到该轨道。
	/// ReanimationId 可为已注册 MOD 重动画 Id（如 "my_mod:zombie.armored"），或原版 ReanimationType 名（如 "REANIM_SNOWPEA"）。
	/// </summary>
	public sealed class ModEntityAnimationBinding
	{
		public string ReanimationId = string.Empty;
		/// <summary>为空=替换僵尸/植物主体重动画；非空=挂到主体（或附件链）的该名称轨道作为附件。</summary>
		public string ParentTrack = string.Empty;
		public int OffsetX;
		public int OffsetY;
		/// <summary>初始播放的轨道/动画层名；为空时优先 anim_idle，其次 anim_walk，再退回首轨道。</summary>
		public string PlayTrack = string.Empty;
		public ReanimLoopType LoopType = ReanimLoopType.REANIM_LOOP;
		/// <summary>播放速率；0 使用该重动画定义的原生 FPS。</summary>
		public float AnimRate;
		/// <summary>附件缩放（仅 ParentTrack 非空时生效）；默认 1。</summary>
		public float ScaleX = 1f;
		public float ScaleY = 1f;
		/// <summary>附件旋转角度（度，仅 ParentTrack 非空时生效）；默认 0。</summary>
		public float RotationDegrees;
	}

	/// <summary>
	/// 新增僵尸/植物（以及任意存活 Zombie/Plant 实体）的自定义重动画门面。
	/// 支持两类动画源：ModReanimRegistry 注册的自定义重动画（JSON/XNB/legacy），以及原版 ReanimationType。
	/// 定义级通过 ModZombieArchetypeDefinition.Animations / ModPlantDefinition.Animations 声明；运行时可直接调用本类。
	/// </summary>
	public static class ModEntityAnimationApi
	{
		private sealed class AttachmentTransformSpec
		{
			public float OffsetX, OffsetY, ScaleX, ScaleY, RotationRadians;
		}
		// 保存原版附件（如挂在 anim_head1 的植物头）声明的偏移/镜像/旋转，并在僵尸每帧更新时强制写回附件 offset。
		// 读档重建或重动画状态恢复可能把 offset 重置为单位矩阵/仅平移，导致植物头失去 ScaleX=-1 镜像而朝右；逐帧写回可保证朝向和位置稳定。
		private static readonly ConditionalWeakTable<Reanimation, Dictionary<string, AttachmentTransformSpec>> sAttachmentTransforms = new ConditionalWeakTable<Reanimation, Dictionary<string, AttachmentTransformSpec>>();
		private static readonly ConditionalWeakTable<Reanimation, Dictionary<string, SexyColor>> sAttachmentColors = new ConditionalWeakTable<Reanimation, Dictionary<string, SexyColor>>();
		private static readonly ConditionalWeakTable<Reanimation, Dictionary<string, SexyColor>> sAttachmentTemporaryColors = new ConditionalWeakTable<Reanimation, Dictionary<string, SexyColor>>();
		/// <summary>父重动画回池/复用前失效其 MOD 附件变换、持久/临时着色缓存，避免旧状态污染新动画。</summary>
		internal static void InvalidateParentRuntime(Reanimation parent)
		{
			if (parent == null) return;
			try { sAttachmentTransforms.Remove(parent); } catch { }
			try { sAttachmentColors.Remove(parent); } catch { }
			try { sAttachmentTemporaryColors.Remove(parent); } catch { }
			try { ModAnimTrackApi.ForgetParentHighlight(parent); } catch { }
		}

		internal static void EnforceAttachmentTransforms(object entity)
		{
			try
			{
				Reanimation parent;
				if (!TryGetPrimaryAnimation(entity, out parent) || parent == null || parent.mTrackInstances == null) return;
				Dictionary<string, AttachmentTransformSpec> specs;
				Dictionary<string, SexyColor> colors;
				sAttachmentTransforms.TryGetValue(parent, out specs);
				sAttachmentColors.TryGetValue(parent, out colors);
				if (specs != null) foreach (KeyValuePair<string, AttachmentTransformSpec> kv in specs)
				{
					Attachment attachment = null;
					ReanimatorTrackInstance ti = parent.GetTrackInstanceByName(kv.Key);
					if (ti != null) attachment = ti.mAttachmentID;
					if (attachment == null || attachment.mEffectArray == null) continue;
					AttachmentTransformSpec spec = kv.Value;
					int count = Math.Min(attachment.mNumEffects, attachment.mEffectArray.Length);
					for (int i = 0; i < count; i++)
					{
						AttachEffect effect = attachment.mEffectArray[i];
						if (effect == null || effect.mEffectType != EffectType.EFFECT_REANIM) continue;
						// 仅对仍挂在本轨道的原版附件写回变换；自定义附件由 ModReanimRegistry 自己维护矩阵。
						if (!(effect.mEffectID is Reanimation)) continue;
						TodCommon.TodScaleRotateTransformMatrix(ref effect.mOffset.mMatrix, spec.OffsetX, spec.OffsetY, spec.RotationRadians, spec.ScaleX, spec.ScaleY);
						SexyColor wantedColor;
						if (colors != null && colors.TryGetValue(kv.Key, out wantedColor)) ((Reanimation)effect.mEffectID).mColorOverride = wantedColor;
					}
					// 立即把刚写回的 offset 与父轨道当前矩阵合成到子重动画 mOverlayMatrix；
					// 预览/暂停界面不一定再跑父重动画 Update，若只改 offset 会继续用旧的未镜像矩阵朝右。
					int trackIndex = parent.FindTrackIndex(kv.Key);
					SexyTransform2D parentOverlay;
					parent.GetAttachmentOverlayMatrix(trackIndex, out parentOverlay);
					attachment.SetMatrix(ref parentOverlay);
				}
				// 自定义重动画附件可能没有登记变换（由 ModReanimRegistry 维护矩阵），但仍需支持临时高亮着色。
				if (colors != null) foreach (KeyValuePair<string, SexyColor> ck in colors)
				{
					ReanimatorTrackInstance cti = parent.GetTrackInstanceByName(ck.Key);
					Attachment cAttachment = cti != null ? cti.mAttachmentID : null;
					if (cAttachment == null || cAttachment.mEffectArray == null) continue;
					int cCount = Math.Min(cAttachment.mNumEffects, cAttachment.mEffectArray.Length);
					for (int ci = 0; ci < cCount; ci++)
					{
						AttachEffect ce = cAttachment.mEffectArray[ci];
						if (ce != null && ce.mEffectType == EffectType.EFFECT_REANIM && ce.mEffectID is Reanimation) ((Reanimation)ce.mEffectID).mColorOverride = ck.Value;
					}
				}
				Dictionary<string, SexyColor> temporary;
				if (sAttachmentTemporaryColors.TryGetValue(parent, out temporary) && temporary != null) foreach (KeyValuePair<string, SexyColor> tk in temporary)
				{
					ReanimatorTrackInstance tti = parent.GetTrackInstanceByName(tk.Key);
					Reanimation childAnim = tti != null && tti.mAttachmentID != null ? GlobalMembersAttachment.FindReanimAttachment(tti.mAttachmentID) : null;
					if (childAnim != null) childAnim.mColorOverride = tk.Value;
				}
			}
			catch { }
		}

		private static bool Finite(float v) { return !float.IsNaN(v) && !float.IsInfinity(v); }
		private static void Log(string method, string message) { try { ModDiagnostics.Log("EntityAnim", method + ": " + message); } catch { } }

		internal static bool TryResolveAnimation(string theId, string theOwnerId, out ReanimatorDefinition theDefinition, out ReanimationType theOriginalType, out long theToken, out string theCanonicalId, out ModReanimRegistry.Entry theEntry)
		{
			theDefinition = null; theOriginalType = ReanimationType.REANIM_NONE; theToken = 0; theCanonicalId = null; theEntry = null;
			if (string.IsNullOrWhiteSpace(theId)) return false;
			string raw = theId.Trim();
			ReanimationType original;
			if (raw.StartsWith("REANIM_", StringComparison.OrdinalIgnoreCase) && Enum.TryParse<ReanimationType>(raw, true, out original) && original != ReanimationType.REANIM_NONE)
			{
				try
				{
					ReanimatorXnaHelpers.ReanimatorEnsureDefinitionLoaded(original, false);
					theDefinition = ReanimatorXnaHelpers.gReanimatorDefArray[(int)original];
					theOriginalType = original;
					theCanonicalId = original.ToString();
					return theDefinition != null;
				}
				catch (Exception ex) { Log("resolve-original", raw + " -> " + ex.Message); return false; }
			}
			string key = raw;
			if (key.IndexOf(':') < 0 && !string.IsNullOrEmpty(theOwnerId)) key = theOwnerId + ":" + key;
			ModReanimRegistry.Entry entry;
			if (ModReanimRegistry.TryResolveDefinition(key, out entry) && entry != null)
			{
				theDefinition = entry.PackOverride ?? entry.Engine;
				theEntry = entry;
				theOriginalType = ReanimationType.REANIM_NONE;
				theToken = 0;
				theCanonicalId = entry.Def != null ? entry.Def.NamespacedId : key;
				return theDefinition != null;
			}
			Log("resolve", "动画不存在或未激活: " + raw);
			return false;
		}

		private static string ChoosePlayTrack(Reanimation theAnim, ReanimatorDefinition theDef, string thePreferred, ReanimationType theOriginalType)
		{
			if (!string.IsNullOrWhiteSpace(thePreferred)) return thePreferred.Trim();
			if (theAnim.TrackExists("anim_idle")) return "anim_idle";
			if (theAnim.TrackExists("anim_walk")) return "anim_walk";
			// 原版僵尸/植物主体仍会按原版动画层名驱动；缺失时 FindTrackIndex 自动回退轨道 0。
			if (theOriginalType != ReanimationType.REANIM_NONE) return "anim_idle";
			if (theDef != null && theDef.mTrackCount > 0 && theDef.mTracks != null && theDef.mTracks.Length > 0) return theDef.mTracks[0].mName;
			return null;
		}

		private static void PlayOn(Reanimation theAnim, ReanimatorDefinition theDef, ReanimationType theOriginalType, string thePreferredTrack, ReanimLoopType theLoop, float theRate)
		{
			float rate = Finite(theRate) && Math.Abs(theRate) > 0.0001f ? theRate : (theDef != null && Finite(theDef.mFPS) && Math.Abs(theDef.mFPS) > 0.0001f ? theDef.mFPS : 12f);
			theAnim.mLoopType = theLoop;
			theAnim.mAnimRate = rate;
			string trackName = ChoosePlayTrack(theAnim, theDef, thePreferredTrack, theOriginalType);
			if (string.IsNullOrEmpty(trackName))
			{
				theAnim.mAnimTime = 0f; theAnim.mLastFrameTime = -1f; theAnim.mLoopCount = 0;
				return;
			}
			theAnim.PlayReanim(trackName, theLoop, 0, rate);
			theAnim.mAnimRate = rate;
		}

		private static bool TryGetPrimaryAnimation(object entity, out Reanimation anim)
		{
			anim = null;
			try
			{
				Zombie z = entity as Zombie;
				if (z != null) { anim = z.mBodyReanimID; return anim != null; }
				Plant p = entity as Plant;
				if (p != null) { anim = p.mBodyReanimID; return anim != null; }
			}
			catch { }
			return false;
		}

		private static bool SetBodyCore(object entity, string animationId, string ownerId, string playTrack, ReanimLoopType loopType, float animRate)
		{
			try
			{
				if (entity == null || string.IsNullOrWhiteSpace(animationId)) return false;
				ReanimatorDefinition def; ReanimationType original; long token; string canonical; ModReanimRegistry.Entry entry;
				if (!TryResolveAnimation(animationId, ownerId, out def, out original, out token, out canonical, out entry)) return false;
				Zombie z = entity as Zombie;
				Plant p = entity as Plant;
				if (z == null && p == null) { Log("SetBody", "目标不是 Zombie/Plant"); return false; }
				if (z != null)
				{
					// 替换主体时去掉原版植物头等旧附件，避免残留旧外观。
					if (z.mSpecialHeadReanimID != null && z.mApp != null) { z.mApp.RemoveReanimation(ref z.mSpecialHeadReanimID); z.mSpecialHeadReanimID = null; }
				}
				else
				{
					// 原版植物有独立头部/闪烁/光照/睡眠重动画 ID；自定义主体时一并移除，改由主体+Animations 附件定义外观。
					if (p.mApp != null)
					{
						if (p.mHeadReanimID != null) { p.mApp.RemoveReanimation(ref p.mHeadReanimID); p.mHeadReanimID = null; }
						if (p.mHeadReanimID2 != null) { p.mApp.RemoveReanimation(ref p.mHeadReanimID2); p.mHeadReanimID2 = null; }
						if (p.mHeadReanimID3 != null) { p.mApp.RemoveReanimation(ref p.mHeadReanimID3); p.mHeadReanimID3 = null; }
						if (p.mBlinkReanimID != null) { p.mApp.RemoveReanimation(ref p.mBlinkReanimID); p.mBlinkReanimID = null; }
						if (p.mLightReanimID != null) { p.mApp.RemoveReanimation(ref p.mLightReanimID); p.mLightReanimID = null; }
						if (p.mSleepingReanimID != null) { p.mApp.RemoveReanimation(ref p.mSleepingReanimID); p.mSleepingReanimID = null; }
					}
				}
				Reanimation anim;
				if (!TryGetPrimaryAnimation(entity, out anim))
				{
					if (p == null || p.mApp == null) return false;
					// 罕见的无主体重动画植物：创建一个可替换的原版宿主再替换为自定义定义。
					Reanimation created = p.mApp.AddReanimation(p.mX, p.mY, p.mRenderOrder + 1, ReanimationType.REANIM_PEASHOOTER);
					if (created == null) return false;
					created.mIsAttachment = true;
					p.mBodyReanimID = p.mApp.ReanimationGetID(created);
					anim = created;
				}
				anim.ReanimationReplaceDefinition(def, original, token);
				try { sAttachmentTransforms.Remove(anim); } catch { }
				try { sAttachmentColors.Remove(anim); } catch { }
				if (z != null)
				{
					// 新轨道实例默认都在渲染组0；不重套 SetupReanimLayers 会把原版 REANIM_ZOMBIE 里默认隐藏的路障/铁桶/黄油/旗手等图层全部露出来。
					try { Zombie.SetupReanimLayers(anim, z.mZombieType); } catch { }
					if (anim.TrackExists("zombie_butter")) anim.AssignRenderGroupToTrack("zombie_butter", -1);
					// 位于泳池行或已进入水域时恢复原版鸭子救生圈图层（新轨道默认被 SetupReanimLayers 隐藏）。
					bool inWater = z.mInPool;
					if (!inWater && z.mBoard != null && z.mBoard.mPlantRow != null && z.mRow >= 0 && z.mRow < z.mBoard.mPlantRow.Length && z.mBoard.mPlantRow[z.mRow] == PlantRowType.PLANTROW_POOL) inWater = true;
					if (inWater) anim.AssignRenderGroupToPrefix("Zombie_duckytube", 0);
					// 原版僵尸行走位移由本体重动画的 _ground 轨道逐帧速度驱动；换成没有地面轨道的自定义动画时回退 mVelX 位移。
					z.mHasGroundTrack = anim.TrackExists(Reanimation.ReanimTrackId__ground);
				}
				string chosenPlayTrack = playTrack;
				if (z != null && z.mBoard != null && (string.IsNullOrWhiteSpace(chosenPlayTrack) || string.Equals(chosenPlayTrack, "anim_idle", StringComparison.OrdinalIgnoreCase)))
				{
					// 已上场的僵尸主体不能停在 idle 层：没有行走帧时 _ground 速度=0，会让整个僵尸看起来不移动。
					if (anim.TrackExists("anim_walk2")) chosenPlayTrack = "anim_walk2";
					else if (anim.TrackExists("anim_walk")) chosenPlayTrack = "anim_walk";
				}
				PlayOn(anim, def, original, chosenPlayTrack, loopType, animRate);
				if (z != null) { z.mOrginalAnimRate = anim.mAnimRate; try { z.UpdateAnimSpeed(); } catch { } }
				Log("SetBody", (z != null ? "zombie" : "plant") + " -> " + canonical + " play=" + (playTrack ?? "auto") + " rate=" + anim.mAnimRate);
				return true;
			}
			catch (Exception ex) { Log("SetBody", "异常: " + ex.Message); return false; }
		}

		/// <summary>
		/// 运行时替换僵尸/植物的主体重动画。animationId 可为 MOD 重动画 Id（本地 Id 按当前 Owner 解析）或原版 ReanimationType 名。
		/// playTrack 为空时一般优先 anim_idle、anim_walk、首轨（原版动画缺失 anim_idle/anim_walk 时以 anim_idle 交给轨道 0 回退）；已上场的僵尸主体则优先改播 anim_walk2/anim_walk 行走层。animRate=0 使用定义原生 FPS（无效时回退 12）。
		/// </summary>
		public static bool SetBodyAnimation(object entity, string animationId, string playTrack = null, ReanimLoopType loopType = ReanimLoopType.REANIM_LOOP, float animRate = 0f)
		{
			return SetBodyCore(entity, animationId, null, playTrack, loopType, animRate) || (string.IsNullOrEmpty(ModContext.CurrentOwnerId) ? false : SetBodyCore(entity, animationId, ModContext.CurrentOwnerId, playTrack, loopType, animRate));
		}

		private static bool AttachCore(object entity, string parentTrack, string animationId, string ownerId, int dx, int dy, string playTrack, ReanimLoopType loopType, float animRate, float scaleX = 1f, float scaleY = 1f, float rotationDegrees = 0f)
		{
			try
			{
				if (entity == null || string.IsNullOrWhiteSpace(parentTrack) || string.IsNullOrWhiteSpace(animationId)) return false;
				ReanimatorDefinition def; ReanimationType original; long token; string canonical; ModReanimRegistry.Entry entry;
				if (!TryResolveAnimation(animationId, ownerId, out def, out original, out token, out canonical, out entry)) return false;
				Reanimation parent;
				if (!TryGetPrimaryAnimation(entity, out parent)) { Log("Attach", "父实体无主体重动画"); return false; }
				string trackName = parentTrack.Trim();
				if (!parent.TrackExists(trackName)) { Log("Attach", "父轨道不存在: " + trackName); return false; }
				ReanimatorTrackInstance track = parent.GetTrackInstanceByName(trackName);
				if (track == null) return false;
				if (track.mAttachmentID != null)
				{
					try { GlobalMembersAttachment.AttachmentDetach(ref track.mAttachmentID); } catch { }
				}
				Reanimation child = null;
				if (original != ReanimationType.REANIM_NONE)
				{
					Zombie z = entity as Zombie;
					Plant p = entity as Plant;
					LawnApp app = z != null ? z.mApp : (p != null ? p.mApp : null);
					if (app == null) return false;
					child = app.AddReanimation(0f, 0f, parent.mRenderOrder, original);
					if (child == null) return false;
					AttachEffect attach = GlobalMembersAttachment.AttachReanim(ref track.mAttachmentID, child, dx, dy);
					if (track.mAttachmentID == null) return false;
					if (attach != null && (Math.Abs(scaleX - 1f) > 0.0001f || Math.Abs(scaleY - 1f) > 0.0001f || Math.Abs(rotationDegrees) > 0.0001f))
					{
						TodCommon.TodScaleRotateTransformMatrix(ref attach.mOffset.mMatrix, dx, dy, rotationDegrees * (float)Math.PI / 180f, Math.Abs(scaleX) > 0.0001f ? scaleX : 1f, Math.Abs(scaleY) > 0.0001f ? scaleY : 1f);
					}
					Dictionary<string, AttachmentTransformSpec> specs = sAttachmentTransforms.GetOrCreateValue(parent);
					specs[trackName.ToLowerInvariant()] = new AttachmentTransformSpec { OffsetX = dx, OffsetY = dy, ScaleX = Math.Abs(scaleX) > 0.0001f ? scaleX : 1f, ScaleY = Math.Abs(scaleY) > 0.0001f ? scaleY : 1f, RotationRadians = rotationDegrees * (float)Math.PI / 180f };
				}
				else
				{
					int handle = ModReanimRegistry.CreateInstance(entry, 0f, 0f, parent.mRenderOrder, true, parent, track, dx, dy, scaleX, scaleY, rotationDegrees * (float)Math.PI / 180f);
					if (handle <= 0) return false;
					ModReanimRegistry.Instance inst;
					if (!ModReanimRegistry.TryResolveHandle(handle, out inst) || inst == null) return false;
					child = inst.Anim;
				}
				if (child == null) return false;
				PlayOn(child, def, original, playTrack, loopType, animRate);
				Log("Attach", "parent=" + (entity.GetType().Name) + " track=" + trackName + " -> " + canonical + " rate=" + child.mAnimRate);
				return true;
			}
			catch (Exception ex) { Log("Attach", "异常: " + ex.Message); return false; }
		}

		/// <summary>向僵尸/植物主体的指定轨道挂接一个自定义或原版重动画附件；返回是否成功。</summary>
		public static bool AttachAnimation(object entity, string parentTrack, string animationId, int dx = 0, int dy = 0, string playTrack = null, ReanimLoopType loopType = ReanimLoopType.REANIM_LOOP, float animRate = 0f, float scaleX = 1f, float scaleY = 1f, float rotationDegrees = 0f)
		{
			if (AttachCore(entity, parentTrack, animationId, null, dx, dy, playTrack, loopType, animRate, scaleX, scaleY, rotationDegrees)) return true;
			string owner = ModContext.CurrentOwnerId;
			return !string.IsNullOrEmpty(owner) && AttachCore(entity, parentTrack, animationId, owner, dx, dy, playTrack, loopType, animRate, scaleX, scaleY, rotationDegrees);
		}

		/// <summary>应用定义级动画绑定列表：先应用首个主体替换（ParentTrack 为空），再按顺序挂接所有附件。</summary>
		public static bool ApplyBindings(object entity, IList<ModEntityAnimationBinding> bindings, string ownerId = null)
		{
			if (entity == null || bindings == null || bindings.Count == 0) return false;
			bool anyBody = false, anyAttach = false; bool allOk = true;
			for (int i = 0; i < bindings.Count; i++)
			{
				ModEntityAnimationBinding b = bindings[i];
				if (b == null || string.IsNullOrWhiteSpace(b.ReanimationId)) continue;
				if (string.IsNullOrWhiteSpace(b.ParentTrack))
				{
					if (anyBody) { Log("ApplyBindings", "忽略重复的主体动画绑定: " + b.ReanimationId); continue; }
					anyBody = true;
					bool ok = SetBodyCore(entity, b.ReanimationId, ownerId, b.PlayTrack, b.LoopType, b.AnimRate);
					allOk &= ok;
					if (!ok) Log("ApplyBindings", "主体动画绑定失败: " + b.ReanimationId);
				}
			}
			for (int i = 0; i < bindings.Count; i++)
			{
				ModEntityAnimationBinding b = bindings[i];
				if (b == null || string.IsNullOrWhiteSpace(b.ReanimationId) || string.IsNullOrWhiteSpace(b.ParentTrack)) continue;
				anyAttach = true;
				bool ok = AttachCore(entity, b.ParentTrack, b.ReanimationId, ownerId, b.OffsetX, b.OffsetY, b.PlayTrack, b.LoopType, b.AnimRate, b.ScaleX, b.ScaleY, b.RotationDegrees);
				allOk &= ok;
				if (!ok) Log("ApplyBindings", "附件动画绑定失败: track=" + b.ParentTrack + " id=" + b.ReanimationId);
			}
			return (anyBody || anyAttach) && allOk;
		}

		/// <summary>对实体所有重动画（主体、特殊头、附件链）播放指定轨道，等价于 ModAnimTrackApi.PlayTrackAnimation 的语义。</summary>
		public static bool PlayEntityAnimation(object entity, string trackName, ReanimLoopType loopType = ReanimLoopType.REANIM_LOOP, int blendTicks = 0, float animRate = 0f)
		{
			return ModAnimTrackApi.PlayTrackAnimation(entity, trackName, loopType, blendTicks, animRate);
		}

		private static Reanimation GetAttachmentOnTrack(object entity, string parentTrack)
		{
			try
			{
				if (entity == null || string.IsNullOrWhiteSpace(parentTrack)) return null;
				Reanimation parent;
				if (!TryGetPrimaryAnimation(entity, out parent) || parent == null || parent.mTrackInstances == null) return null;
				string trackName = parentTrack.Trim();
				if (!parent.TrackExists(trackName)) return null;
				ReanimatorTrackInstance ti = parent.GetTrackInstanceByName(trackName);
				if (ti == null || ti.mAttachmentID == null) return null;
				Reanimation child = GlobalMembersAttachment.FindReanimAttachment(ti.mAttachmentID);
				return child != null && !child.mDead ? child : null;
			}
			catch { return null; }
		}

		/// <summary>查询主体指定挂点轨道上的附件重动画是否包含某轨道（如判断原版植物头是否带 anim_shooting 投掷动画）。</summary>
		public static bool AttachmentTrackExists(object entity, string parentTrack, string trackName)
		{
			Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
			return child != null && !string.IsNullOrWhiteSpace(trackName) && child.TrackExists(trackName);
		}

		/// <summary>列出主体指定挂点轨道上附件重动画的全部轨道名。</summary>
		public static string[] GetAttachmentTrackNames(object entity, string parentTrack)
		{
			List<string> names = new List<string>();
			Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
			if (child == null || child.mDefinition == null || child.mDefinition.mTracks == null) return names.ToArray();
			int count = Math.Min((int)child.mDefinition.mTrackCount, child.mDefinition.mTracks.Length);
			for (int i = 0; i < count; i++)
			{
				string name = child.mDefinition.mTracks[i] != null ? child.mDefinition.mTracks[i].mName : null;
				if (!string.IsNullOrEmpty(name)) names.Add(name);
			}
			return names.ToArray();
		}

		/// <summary>
		/// 对主体指定挂点上的附件播放动画层（只作用于该附件，不会误命中主体的同名轨道）。
		/// 例如原版投手头部/挂件：先用 anim_shooting/PLAY_ONCE_AND_HOLD 触发投掷动画，再切回 anim_idle/REANIM_LOOP。
		/// </summary>
		public static bool PlayAttachmentAnimation(object entity, string parentTrack, string trackName, ReanimLoopType loopType = ReanimLoopType.REANIM_LOOP, int blendTicks = 0, float animRate = 0f)
		{
			try
			{
				if (string.IsNullOrWhiteSpace(trackName)) return false;
				Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
				if (child == null || !child.TrackExists(trackName)) return false;
				string found = trackName.Trim();
				for (int i = 0; i < Math.Min((int)child.mDefinition.mTrackCount, child.mDefinition.mTracks.Length); i++)
				{
					if (string.Equals(child.mDefinition.mTracks[i].mName, found, StringComparison.OrdinalIgnoreCase)) { found = child.mDefinition.mTracks[i].mName; break; }
				}
				float rate = Finite(animRate) && Math.Abs(animRate) > 0.0001f ? animRate : (Math.Abs(child.mAnimRate) > 0.0001f ? child.mAnimRate : child.mDefinition.mFPS);
				child.PlayReanim(found, loopType, (byte)Math.Max(0, Math.Min(255, blendTicks)), rate);
				child.mLoopType = loopType;
				child.mAnimRate = rate;
				return true;
			}
			catch (Exception ex) { Log("PlayAttachmentAnimation", ex.Message); return false; }
		}

		/// <summary>设置挂点附件重动画中指定前缀轨道的渲染组（0显示，-1隐藏），例如玉米投手挂件的 Cornpult_kernal / Cornpult_butter。</summary>
		public static bool SetAttachmentTrackPrefixRenderGroup(object entity, string parentTrack, string trackPrefix, int renderGroup)
		{
			try
			{
				Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
				if (child == null || string.IsNullOrWhiteSpace(trackPrefix)) return false;
				child.AssignRenderGroupToPrefix(trackPrefix.Trim(), renderGroup);
				return true;
			}
			catch (Exception ex) { Log("SetAttachmentTrackPrefixRenderGroup", ex.Message); return false; }
		}

		/// <summary>
		/// 运行时实时修改挂点附件（如植物头）的偏移/旋转/缩放：立即写回 AttachEffect.mOffset 并刷新子重动画 mOverlayMatrix，同时登记为后续每帧强制维护的变换。
		/// 可用于可视化调参工具实时拖动头部；之后新刷出的僵尸仍读取定义里的 Animations 数值。
		/// </summary>
		public static bool SetAttachmentTransform(object entity, string parentTrack, float offsetX, float offsetY, float rotationDegrees = 0f, float scaleX = 1f, float scaleY = 1f)
		{
			try
			{
				if (entity == null || string.IsNullOrWhiteSpace(parentTrack)) return false;
				Reanimation parent;
				if (!TryGetPrimaryAnimation(entity, out parent) || parent == null) return false;
				string trackName = parentTrack.Trim();
				if (!parent.TrackExists(trackName)) return false;
				ReanimatorTrackInstance ti = parent.GetTrackInstanceByName(trackName);
				if (ti == null || ti.mAttachmentID == null) return false;
				Attachment attachment = ti.mAttachmentID;
				float rot = (Finite(rotationDegrees) ? rotationDegrees : 0f) * (float)Math.PI / 180f;
				float sx = Finite(scaleX) && Math.Abs(scaleX) > 0.0001f ? scaleX : 1f;
				float sy = Finite(scaleY) && Math.Abs(scaleY) > 0.0001f ? scaleY : 1f;
				bool any = false;
				int count = Math.Min(attachment.mNumEffects, attachment.mEffectArray.Length);
				for (int i = 0; i < count; i++)
				{
					AttachEffect effect = attachment.mEffectArray[i];
					if (effect == null || effect.mEffectType != EffectType.EFFECT_REANIM) continue;
					TodCommon.TodScaleRotateTransformMatrix(ref effect.mOffset.mMatrix, offsetX, offsetY, rot, sx, sy);
					any = true;
				}
				if (!any) return false;
				Dictionary<string, AttachmentTransformSpec> specs = sAttachmentTransforms.GetOrCreateValue(parent);
				specs[trackName.ToLowerInvariant()] = new AttachmentTransformSpec { OffsetX = offsetX, OffsetY = offsetY, ScaleX = sx, ScaleY = sy, RotationRadians = rot };
				SexyTransform2D parentOverlay;
				parent.GetAttachmentOverlayMatrix(parent.FindTrackIndex(trackName), out parentOverlay);
				attachment.SetMatrix(ref parentOverlay);
				return true;
			}
			catch (Exception ex) { Log("SetAttachmentTransform", ex.Message); return false; }
		}

		/// <summary>设置挂点附件重动画的整体着色（如选中部位短暂渲染为黑色高亮）；传白色恢复。只影响指定附件子重动画。</summary>
		public static bool SetAttachmentColor(object entity, string parentTrack, SexyColor color)
		{
			try
			{
				Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
				if (child == null || child.mDead) return false;
				child.mColorOverride = color;
				Reanimation parent;
				if (TryGetPrimaryAnimation(entity, out parent) && parent != null)
				{
					Dictionary<string, SexyColor> colors = sAttachmentColors.GetOrCreateValue(parent);
					colors[parentTrack.Trim().ToLowerInvariant()] = color;
				}
				return true;
			}
			catch (Exception ex) { Log("SetAttachmentColor", ex.Message); return false; }
		}

		/// <summary>纯临时叠加着色（例如部件高亮）：仅覆盖当前显示，不改写持久附件颜色表；清除后父动画颜色可继续传下来。</summary>
		internal static bool SetAttachmentTemporaryColor(object entity, string parentTrack, SexyColor color)
		{
			try
			{
				Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
				Reanimation parent;
				if (child == null || child.mDead || !TryGetPrimaryAnimation(entity, out parent) || parent == null) return false;
				child.mColorOverride = color;
				sAttachmentTemporaryColors.GetOrCreateValue(parent)[parentTrack.Trim().ToLowerInvariant()] = color;
				return true;
			}
			catch (Exception ex) { Log("SetAttachmentTemporaryColor", ex.Message); return false; }
		}

		internal static void ClearAttachmentTemporaryColor(object entity, string parentTrack)
		{
			if (string.IsNullOrEmpty(parentTrack)) return;
			Reanimation parent;
			if (!TryGetPrimaryAnimation(entity, out parent) || parent == null) return;
			Dictionary<string, SexyColor> temporary;
			if (sAttachmentTemporaryColors.TryGetValue(parent, out temporary) && temporary != null) temporary.Remove(parentTrack.Trim().ToLowerInvariant());
			string key = parentTrack.Trim().ToLowerInvariant();
			Reanimation attached = GetAttachmentOnTrack(entity, parentTrack);
			if (attached != null)
			{
				Dictionary<string, SexyColor> persistent;
				SexyColor restored;
				attached.mColorOverride = sAttachmentColors.TryGetValue(parent, out persistent) && persistent != null && persistent.TryGetValue(key, out restored) ? restored : new SexyColor(255, 255, 255);
			}
		}

		/// <summary>
		/// 计算挂点附件上某局部坐标（附件自身重动画坐标系，像素单位）对应的世界/棋盘像素位置，用于让发射的子弹精确对齐口腔、投掷篮等动画位置。
		/// localX/localY 例如原版植物发射口偏移：寒冰/双发约(24,-33)、卷心菜(5,-12)、玉米(19,-37)、西瓜/冰西瓜(25,-46)。
		/// 仅支持 Zombie/Plant 宿主；通过附件子重动画当前的 mOverlayMatrix 变换并乘以 Constants.IS，再叠加宿主基准位置（僵尸取 mPosX/mPosY，植物取 mX/mY）；失败返回 false 且输出 0。
		/// </summary>
		public static bool TryGetAttachmentWorldPoint(object entity, string parentTrack, float localX, float localY, out float worldX, out float worldY)
		{
			worldX = 0f; worldY = 0f;
			try
			{
				Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
				if (child == null || child.mDead) return false;
				float baseX, baseY;
				Zombie z = entity as Zombie;
				Plant p = entity as Plant;
				if (z != null) { baseX = z.mPosX; baseY = z.mPosY; }
				else if (p != null) { baseX = p.mX; baseY = p.mY; }
				else return false;
				Matrix m = child.mOverlayMatrix.mMatrix;
				float px = localX * m.M11 + localY * m.M21 + m.M41;
				float py = localX * m.M12 + localY * m.M22 + m.M42;
				worldX = baseX + px * Constants.IS;
				worldY = baseY + py * Constants.IS;
				return true;
			}
			catch (Exception ex) { Log("GetAttachmentWorldPoint", ex.Message); return false; }
		}

		/// <summary>读取挂点附件重动画指定轨道当前帧的局部平移（像素，mTransX/Y*IS），例如原版豌豆射手头部的 anim_stem/anim_idle 偏移。</summary>
		public static bool TryGetAttachmentTrackLocalOffset(object entity, string parentTrack, string trackName, out float localX, out float localY)
		{
			localX = 0f; localY = 0f;
			try
			{
				Reanimation child = GetAttachmentOnTrack(entity, parentTrack);
				if (child == null || string.IsNullOrWhiteSpace(trackName) || !child.TrackExists(trackName)) return false;
				int idx = child.FindTrackIndex(trackName.Trim());
				ReanimatorTransform tx;
				child.GetCurrentTransform(idx, out tx, false);
				if (tx == null) return false;
				localX = tx.mTransX * Constants.IS;
				localY = tx.mTransY * Constants.IS;
				try { tx.PrepareForReuse(); } catch { }
				return true;
			}
			catch (Exception ex) { Log("GetAttachmentTrackLocalOffset", ex.Message); return false; }
		}
	}
}
