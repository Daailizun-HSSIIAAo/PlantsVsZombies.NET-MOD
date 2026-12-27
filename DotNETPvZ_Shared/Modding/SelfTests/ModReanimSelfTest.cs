using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sexy.TodLib;

namespace Lawn.Modding
{
	internal static class ModReanimSelfTest
	{
		private static readonly string Owner = "reanim_selftest" + "_" + System.Guid.NewGuid().ToString("N");
		private static readonly string OtherOwner = "reanim_other" + "_" + System.Guid.NewGuid().ToString("N");
		private static int sCheckNumber;
		private static readonly StringBuilder sFailedChecks = new StringBuilder();

		private sealed class BodyCarrier
		{
			private readonly Reanimation mBodyReanimID;

			public BodyCarrier(Reanimation theAnim)
			{
				mBodyReanimID = theAnim;
			}
		}

		private static void Expect(bool theCondition, ref int thePassed, ref int theFailed)
		{
			sCheckNumber++;
			if (theCondition) thePassed++;
			else
			{
				theFailed++;
				if (sFailedChecks.Length > 0) sFailedChecks.Append(",");
				sFailedChecks.Append("#").Append(sCheckNumber);
			}
		}

		private static bool Rejects(Action theAction)
		{
			try { theAction(); }
			catch (ArgumentException) { return true; }
			catch { return false; }
			return false;
		}

		private static ModReanimDefinition Make(string theId, int theFps, params float[] theDurations)
		{
			ModReanimTrackDef track = new ModReanimTrackDef { Name = "body" };
			for (int i = 0; i < theDurations.Length; i++)
				track.Frames.Add(new ModReanimFrame { Duration = theDurations[i], X = i * 10f, Y = i * 2f, ScaleX = 1f + i, Alpha = 0.5f + i });
			return new ModReanimDefinition { Id = theId, Name = theId, Fps = theFps, Tracks = new List<ModReanimTrackDef> { track } };
		}

		private static ModReanimTrackDef AddTrack(ModReanimDefinition theDef, string theName, int theFrames)
		{
			ModReanimTrackDef track = new ModReanimTrackDef { Name = theName };
			for (int i = 0; i < theFrames; i++) track.Frames.Add(new ModReanimFrame { X = i });
			theDef.Tracks.Add(track);
			return track;
		}

		private static bool RejectsWith(Action theAction, string theNeedle)
		{
			try { theAction(); }
			catch (ArgumentException ex)
			{
				return theNeedle == null || (ex.Message ?? string.Empty).IndexOf(theNeedle, StringComparison.OrdinalIgnoreCase) >= 0;
			}
			catch { return false; }
			return false;
		}

		private static void ExpectRejects(ref int thePassed, ref int theFailed, string theNeedle, string theJson)
		{
			Expect(RejectsWith(delegate { ModReanimRegistry.RegisterReanimFromJson(theJson); }, theNeedle), ref thePassed, ref theFailed);
		}

		private static string RecipeJson(string theId, string theBody)
		{
			return "{\"id\":\"" + theId + "\"," + theBody + "}";
		}

		private static string TracksJson(string theFrames)
		{
			return "\"tracks\":[{\"name\":\"t\",\"frames\":[" + theFrames + "]}]";
		}

		private static string FrameJson(string theFields)
		{
			return "{" + theFields + "}";
		}

		private static bool SameTracks(List<ModReanimTrackDef> theLeft, List<ModReanimTrackDef> theRight)
		{
			if (theLeft == null || theRight == null || theLeft.Count != theRight.Count) return false;
			for (int t = 0; t < theLeft.Count; t++)
			{
				ModReanimTrackDef a = theLeft[t], b = theRight[t];
				if (a.Name != b.Name || a.Frames.Count != b.Frames.Count) return false;
				for (int f = 0; f < a.Frames.Count; f++)
				{
					ModReanimFrame p = a.Frames[f], q = b.Frames[f];
					if (p.Duration != q.Duration || p.X != q.X || p.Y != q.Y || p.ScaleX != q.ScaleX || p.ScaleY != q.ScaleY
						|| p.SkewX != q.SkewX || p.SkewY != q.SkewY || p.Alpha != q.Alpha) return false;
					if ((p.ImageId ?? string.Empty) != (q.ImageId ?? string.Empty) || (p.Text ?? string.Empty) != (q.Text ?? string.Empty)
						|| (p.FontId ?? string.Empty) != (q.FontId ?? string.Empty)) return false;
				}
			}
			return true;
		}

		private static bool SameEngine(ReanimatorDefinition theLeft, ReanimatorDefinition theRight)
		{
			if (theLeft == null || theRight == null) return false;
			if (theLeft.mFPS != theRight.mFPS || theLeft.mTrackCount != theRight.mTrackCount) return false;
			for (int t = 0; t < theLeft.mTrackCount; t++)
			{
				ReanimatorTrack a = theLeft.mTracks[t], b = theRight.mTracks[t];
				if (a.mTransformCount != b.mTransformCount) return false;
				for (int i = 0; i < a.mTransformCount; i++)
				{
					ReanimatorTransform p = a.mTransforms[i], q = b.mTransforms[i];
					if (p.mTransX != q.mTransX || p.mTransY != q.mTransY || p.mScaleX != q.mScaleX || p.mScaleY != q.mScaleY
						|| p.mSkewX != q.mSkewX || p.mSkewY != q.mSkewY || p.mAlpha != q.mAlpha || p.mFrame != q.mFrame) return false;
				}
			}
			return true;
		}

		private static string ReanimDir
		{
			get { return Path.Combine(ModResourceGuard.ModsRoot, Owner, "art", "reanim"); }
		}

		private static void DeleteReanimFixtures(string theOwner)
		{
			string ownerDir = Path.Combine(ModResourceGuard.ModsRoot, theOwner);
			string artDir = Path.Combine(ownerDir, "art");
			string reanimDir = Path.Combine(artDir, "reanim");
			if (Directory.Exists(reanimDir)) Directory.Delete(reanimDir, true);
			if (Directory.Exists(artDir) && Directory.GetFileSystemEntries(artDir).Length == 0) Directory.Delete(artDir);
			if (Directory.Exists(ownerDir) && Directory.GetFileSystemEntries(ownerDir).Length == 0) Directory.Delete(ownerDir);
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string error = null;
			sCheckNumber = 0;
			sFailedChecks.Length = 0;
			EffectSystem effects = null;
			bool ownsEffects = false;
			try
			{
				Cleanup();
				Expect(EffectSystem.gEffectSystem == null, ref passed, ref failed);
				using (ModContext.Activate(new ModOwner(Owner, "ReanimSelfTest", typeof(ModReanimSelfTest).Assembly)))
				{
					// Without an initialized holder registration still works, but no phantom handle is produced.
					ModReanimDefinition idle = ModReanimRegistry.RegisterReanim(Make("idle", 10, 0f, 0f, 0f));
					Expect(ModReanimApi.AddReanimById("idle", 0, 0) == 0 && ModReanimRegistry.UnregisterReanim("idle"),
						ref passed, ref failed);

					// ---- definition validation, owner scoping, snapshots and replacement ----
					ModReanimDefinition def = Make("wave", 10, 0f, 0f, 0f);
					ModReanimDefinition registered = ModReanimRegistry.RegisterReanim(def);
					Expect(ReferenceEquals(registered, def) && registered.IsActive && registered.OwnerId == Owner
						&& registered.Id == "wave" && registered.NamespacedId == Owner + ":wave"
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("wave"), registered)
						&& ReferenceEquals(ModReanimRegistry.GetReanimById(Owner + ":wave"), registered),
						ref passed, ref failed);
					using (ModContext.Activate(new ModOwner(OtherOwner, "ReanimOther", typeof(ModReanimSelfTest).Assembly)))
					{
						Expect(ModReanimRegistry.GetReanimById("wave") == null && ModReanimRegistry.GetReanimById(Owner + ":wave") == registered,
							ref passed, ref failed);
						ModReanimDefinition other = ModReanimRegistry.RegisterReanim(Make("wave", 10, 0f));
						Expect(other.NamespacedId == OtherOwner + ":wave" && registered.IsActive
							&& !ReferenceEquals(ModReanimRegistry.GetReanimById("wave"), registered),
							ref passed, ref failed);
					}
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanim(null); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(new ModReanimDefinition()); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("bad", 0, 0f)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("bad", 241, 0f)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("bad", 10, -1f)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("bad", 10, float.NaN)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("bad", 10, 60.1f)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("", 10, 0f)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("a:b:c", 10, 0f)); })
						&& Rejects(delegate { ModReanimRegistry.RegisterReanim(Make("trail:", 10, 0f)); }),
						ref passed, ref failed);
					ModReanimDefinition duplicateTracks = Make("dup", 10, 0f);
					duplicateTracks.Tracks.Add(new ModReanimTrackDef { Name = "BODY", Frames = new List<ModReanimFrame> { new ModReanimFrame() } });
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanim(duplicateTracks); }), ref passed, ref failed);
					ModReanimDefinition noFrames = Make("empty", 10, 0f);
					noFrames.Tracks[0].Frames.Clear();
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanim(noFrames); }), ref passed, ref failed);
					ModReanimDefinition tooMany = Make("huge", 10);
					for (int i = 0; i < 4097; i++) tooMany.Tracks[0].Frames.Add(new ModReanimFrame());
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanim(tooMany); }), ref passed, ref failed);
					ModReanimDefinition nanFrame = Make("nan", 10, 0f);
					nanFrame.Tracks[0].Frames[0].ScaleX = float.PositiveInfinity;
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanim(nanFrame); }), ref passed, ref failed);

					// Registration snapshots the caller's mutable lists/objects; editing them cannot corrupt the native build.
					ModReanimDefinition mutable = Make("snapshot", 10, 0f, 0f);
					ModReanimRegistry.RegisterReanim(mutable);
					mutable.Tracks[0].Frames[0].X = 999f;
					mutable.Tracks[0].Frames[1].Duration = 55f;
					mutable.Tracks.Clear();

					// ---- native holder, uniform timeline, animation advancement and handle invalidation ----
					if (EffectSystem.gEffectSystem == null)
					{
						effects = new EffectSystem();
						effects.EffectSystemInitialize();
						ownsEffects = true;
					}
					else effects = EffectSystem.gEffectSystem;
					Expect(EffectSystem.gEffectSystem == effects && effects.mReanimationHolder != null, ref passed, ref failed);

					ModReanimDefinition uniform = Make("uniform", 10, 0f, 0f, 0f);
					ModReanimRegistry.RegisterReanim(uniform);
					ModReanimRegistry.Entry uniformEntry;
					Expect(ModReanimRegistry.TryResolveDefinition("uniform", out uniformEntry) && uniformEntry.Engine != null
						&& uniformEntry.Engine.mFPS == 10f && uniformEntry.Engine.mTrackCount == 1
						&& uniformEntry.Engine.mTracks[0].mTransformCount == 3 && uniformEntry.Source[0].Frames[0].X == 0f,
						ref passed, ref failed);
					int uniformHandle = ModReanimApi.AddReanimById("uniform", 123, 456, 71);
					ModReanimInfo info;
					ModReanimRegistry.Instance uniformInstance;
					Expect(uniformHandle > 0 && ModReanimApi.TryGetReanim(uniformHandle, out info)
						&& info.Handle == uniformHandle && info.OwnerId == Owner && info.ReanimId == "uniform"
						&& info.NamespacedId == Owner + ":uniform" && info.IsAlive && !info.IsAttachment
						&& info.RenderOrder == 71 && info.AnimTime == 0f,
						ref passed, ref failed);
					Expect(ModReanimRegistry.TryResolveHandle(uniformHandle, out uniformInstance)
						&& uniformInstance.Anim.mDefinition == uniformEntry.Engine && uniformInstance.Anim.mAnimRate == 10f
						&& uniformInstance.Anim.mFrameCount == 3f && uniformInstance.Anim.mOverlayMatrix.mMatrix.M41 == 123f
						&& uniformInstance.Anim.mOverlayMatrix.mMatrix.M42 == 456f
						&& uniformInstance.Anim.mRenderOrder == 71 && uniformInstance.Anim.mActive
						&& effects.mReanimationHolder.mReanimations.Contains(uniformInstance.Anim),
						ref passed, ref failed);
					float before = uniformInstance.Anim.mAnimTime;
					effects.Update();
					Expect(uniformInstance.Anim.mAnimTime > before && ModReanimApi.TryGetReanim(uniformHandle, out info) && info.AnimTime > before,
						ref passed, ref failed);
					Expect(ModReanimApi.KillReanim(uniformHandle) && !ModReanimApi.KillReanim(uniformHandle)
						&& !ModReanimApi.TryGetReanim(uniformHandle, out info) && !uniformInstance.Anim.mActive && uniformInstance.Anim.mDead,
						ref passed, ref failed);
					effects.ProcessDeleteQueue();
					Expect(!effects.mReanimationHolder.mReanimations.Contains(uniformInstance.Anim) && uniformInstance.Anim.mModToken == 0
						&& !ModReanimApi.TryGetReanim(uniformHandle, out info),
						ref passed, ref failed);

					// A fresh handle is never confused with a recycled engine object/token.
					int recycledHandle = ModReanimApi.AddReanimById("uniform", 1, 2);
					ModReanimRegistry.Instance recycledInstance = null;
					Expect(recycledHandle > 0 && recycledHandle != uniformHandle
						&& ModReanimRegistry.TryResolveHandle(recycledHandle, out recycledInstance)
						&& recycledInstance.Anim.mActive && !recycledInstance.Anim.mDead
						&& ReferenceEquals(recycledInstance.Anim, uniformInstance.Anim),
						ref passed, ref failed);

					// Natural PLAY_ONCE completion expires the API handle without a Kill call.
					for (int tick = 0; tick < 60 && ModReanimApi.TryGetReanim(recycledHandle, out info); tick++) effects.Update();
					bool expiredNaturally = !ModReanimApi.TryGetReanim(recycledHandle, out info) && !ModReanimApi.KillReanim(recycledHandle);
					effects.ProcessDeleteQueue();
					Expect(expiredNaturally && recycledInstance.Anim.mModToken == 0
						&& !effects.mReanimationHolder.mReanimations.Contains(recycledInstance.Anim),
						ref passed, ref failed);

					// ---- variable durations are sampled onto a uniform native timeline ----
					ModReanimDefinition sampled = Make("sampled", 12, 0.05f, 0.15f);
					ModReanimRegistry.RegisterReanim(sampled);
					ModReanimRegistry.Entry sampledEntry;
					Expect(ModReanimRegistry.TryResolveDefinition("sampled", out sampledEntry)
						&& sampledEntry.Engine.mTracks[0].mTransformCount == 12
						&& Math.Abs(sampledEntry.Engine.mFPS - 60f) < 0.001f
						&& sampledEntry.Engine.mTracks[0].mTransforms[0].mTransX == 0f
						&& sampledEntry.Engine.mTracks[0].mTransforms[2].mTransX == 0f
						&& sampledEntry.Engine.mTracks[0].mTransforms[3].mTransX == 10f
						&& sampledEntry.Engine.mTracks[0].mTransforms[11].mTransX == 10f,
						ref passed, ref failed);
					Expect(sampledEntry.Engine.mTracks[0].mTransforms[1].mScaleX == 1f
						&& sampledEntry.Engine.mTracks[0].mTransforms[1].mAlpha == 0.5f
						&& sampledEntry.Engine.mTracks[0].mTransforms[1].mImage == null
						&& sampledEntry.Engine.mTracks[0].mTransforms[1].mFrame == -1f,
						ref passed, ref failed);
					int sampledHandle = ModReanimApi.AddReanimById("sampled", 0, 0);
					ModReanimRegistry.Instance sampledInstance;
					Expect(sampledHandle > 0 && ModReanimRegistry.TryResolveHandle(sampledHandle, out sampledInstance)
						&& sampledInstance.Anim.mFrameCount == 12f && Math.Abs(sampledInstance.Anim.mAnimRate - 60f) < 0.001f,
						ref passed, ref failed);
					int uniformTick = 0;
					for (int tick = 0; tick < 100 && ModReanimApi.TryGetReanim(sampledHandle, out info); tick++)
					{
						effects.Update();
						uniformTick++;
					}
					// 12 transforms at 60 fps == 0.2 seconds; at 100 Hz native updates that is roughly 20 ticks.
					Expect(uniformTick >= 19 && uniformTick <= 21 && !ModReanimApi.TryGetReanim(sampledHandle, out info),
						ref passed, ref failed);
					effects.ProcessDeleteQueue();

					// A shorter parallel track must not shorten the longest track or read past its own frames.
					ModReanimDefinition multi = Make("multi", 10, 0f, 0f, 0f, 0f);
					AddTrack(multi, "short", 1);
					ModReanimRegistry.RegisterReanim(multi);
					ModReanimRegistry.Entry multiEntry;
					Expect(ModReanimRegistry.TryResolveDefinition("multi", out multiEntry)
						&& multiEntry.Engine.mTracks[0].mTransformCount == 4 && multiEntry.Engine.mTracks[1].mTransformCount == 4
						&& multiEntry.Engine.mTracks[1].mTransforms[3].mTransX == 0f,
						ref passed, ref failed);

					// ---- replacement, unregister and owner cleanup terminate every live instance ----
					ModReanimDefinition replaceOld = ModReanimRegistry.RegisterReanim(Make("replace", 10, 0f, 0f));
					int oldHandle = ModReanimApi.AddReanimById("replace", 0, 0);
					ModReanimDefinition replaceNew = ModReanimRegistry.RegisterReanim(Make("replace", 10, 0f));
					int newHandle = ModReanimApi.AddReanimById("replace", 0, 0);
					Expect(oldHandle > 0 && newHandle > 0 && !ModReanimApi.TryGetReanim(oldHandle, out info)
						&& ModReanimApi.TryGetReanim(newHandle, out info) && !replaceOld.IsActive && replaceNew.IsActive
						&& ModReanimRegistry.UnregisterReanim("replace") && !ModReanimApi.TryGetReanim(newHandle, out info),
						ref passed, ref failed);
					ModReanimRegistry.RegisterReanim(Make("owned", 10, 0f));
					int ownedHandle = ModReanimApi.AddReanimById("owned", 0, 0);
					ModReanimRegistry.RemoveReanimsByOwner(Owner);
					Expect(ownedHandle > 0 && !ModReanimApi.TryGetReanim(ownedHandle, out info) && ModReanimRegistry.GetReanimById("owned") == null
						&& ModReanimRegistry.GetReanimById(OtherOwner + ":wave") != null,
						ref passed, ref failed);
					effects.ProcessDeleteQueue();

					// ---- attachment to a native track and to an entity exposing mBodyReanimID ----
					ModReanimDefinition parentDef = Make("parent", 10, 0f, 0f, 0f);
					parentDef.Tracks[0].Name = "body";
					AddTrack(parentDef, "arm", 2);
					ModReanimRegistry.RegisterReanim(parentDef);
					ModReanimDefinition childDef = Make("child", 10, 0f, 0f);
					ModReanimRegistry.RegisterReanim(childDef);
					int parentHandle = ModReanimApi.AddReanimById("parent", 50, 60);
					ModReanimRegistry.Instance parentInstance = null;
					Expect(parentHandle > 0 && ModReanimRegistry.TryResolveHandle(parentHandle, out parentInstance), ref passed, ref failed);
					Expect(!ModReanimApi.AttachReanimToTrackById(null, "body", "child")
						&& !ModReanimApi.AttachReanimToTrackById(parentInstance.Anim, "missing", "child")
						&& !ModReanimApi.AttachReanimToTrackById(parentInstance.Anim, "body", "missing")
						&& !ModReanimApi.AttachReanimToTrackById(parentInstance.Anim, null, "child"),
						ref passed, ref failed);
					Expect(ModReanimApi.AttachReanimToTrackById(parentInstance.Anim, "arm", "child", 3, 4), ref passed, ref failed);
					// Locate the child through the holder's attachment list.
					ModReanimRegistry.Instance childInstance = null;
					foreach (Reanimation anim in effects.mReanimationHolder.mReanimations)
						if (anim != null && anim.mIsAttachment && anim.mDefinition != parentInstance.Anim.mDefinition && !anim.mDead)
							childInstance = new ModReanimRegistry.Instance { Anim = anim };
					Expect(childInstance != null && childInstance.Anim.mIsAttachment && childInstance.Anim.mActive
						&& childInstance.Anim.mDefinition.mTrackCount == 1 && childInstance.Anim.mDefinition.mTracks[0].mTransformCount == 2
						&& parentInstance.Anim.mTrackInstances[1].mAttachmentID != null,
						ref passed, ref failed);
					BodyCarrier carrier = new BodyCarrier(parentInstance.Anim);
					Expect(ModReanimApi.AttachReanimToTrackById(carrier, "body", "child", -2, 5), ref passed, ref failed);
					Expect(!ModReanimApi.AttachReanimToTrackById(new object(), "body", "child"), ref passed, ref failed);
					int attachedCount = 0;
					foreach (Reanimation anim in effects.mReanimationHolder.mReanimations)
						if (anim != null && anim.mIsAttachment && !anim.mDead) attachedCount++;
					Expect(attachedCount == 2, ref passed, ref failed);
					int beforeKillParent = attachedCount;
					Expect(ModReanimApi.KillReanim(parentHandle) && !ModReanimApi.TryGetReanim(parentHandle, out info),
						ref passed, ref failed);
					effects.ProcessDeleteQueue();
					int afterKillParent = 0;
					foreach (Reanimation anim in effects.mReanimationHolder.mReanimations)
						if (anim != null && anim.mIsAttachment && !anim.mDead) afterKillParent++;
					Expect(beforeKillParent == 2 && afterKillParent == 0, ref passed, ref failed);

					// ---- JSON recipes: schema mapping, validation, idempotency, dry-run and file loading ----
					string jsonDir = ReanimDir;
					string otherJsonDir = Path.Combine(ModResourceGuard.ModsRoot, OtherOwner, "art", "reanim");
					Expect(ModReanimRegistry.LoadReanimFiles().Length == 0 && ModReanimRegistry.LoadReanimFiles(true).Length == 0,
						ref passed, ref failed);

					// Every C# frame/track field has a JSON counterpart; omitted fields keep the C# defaults.
					const string recipeJson = @"{
  ""id"": ""json_wave"",
  ""name"": ""JSON Wave"",
  ""fps"": 15,
  ""tracks"": [
    { ""name"": ""body"", ""frames"": [
        { ""image"": ""fx/star"", ""x"": 5, ""y"": -2.5, ""scaleX"": 1.5, ""scaleY"": 0.75, ""skewX"": 3, ""skewY"": -4, ""alpha"": 0.8, ""duration"": 0.1 },
        { ""text"": ""Hi"", ""font"": ""FONT_CONTINUUMBOLD14OUTLINE"", ""x"": 10, ""duration"": 0.2 },
        { ""duration"": 0.1 }
    ]},
    { ""name"": ""glow"", ""frames"": [ { ""image"": ""fx/star"" } ] }
  ]
}";
					ModReanimDefinition[] jsonWave = ModReanimRegistry.RegisterReanimFromJson(recipeJson);
					ModReanimRegistry.Entry jsonWaveEntry;
					Expect(jsonWave.Length == 1 && ReferenceEquals(jsonWave[0], ModReanimRegistry.GetReanimById("json_wave"))
						&& ReferenceEquals(jsonWave[0], ModReanimRegistry.GetReanimById(Owner + ":json_wave")),
						ref passed, ref failed);
					ModReanimDefinition wave = jsonWave[0];
					Expect(wave.IsActive && wave.OwnerId == Owner && wave.Id == "json_wave" && wave.NamespacedId == Owner + ":json_wave"
						&& wave.Name == "JSON Wave" && wave.Fps == 15 && wave.JsonPath == null && wave.Tracks.Count == 2,
						ref passed, ref failed);
					Expect(ModReanimRegistry.TryResolveDefinition("json_wave", out jsonWaveEntry) && !ReferenceEquals(jsonWaveEntry.Source, wave.Tracks)
						&& jsonWaveEntry.Source.Count == 2 && jsonWaveEntry.Source[0].Name == "body" && jsonWaveEntry.Source[1].Name == "glow"
						&& jsonWaveEntry.Source[0].Frames.Count == 3 && jsonWaveEntry.Source[1].Frames.Count == 1,
						ref passed, ref failed);
					ModReanimFrame w0 = jsonWaveEntry.Source[0].Frames[0];
					ModReanimFrame w1 = jsonWaveEntry.Source[0].Frames[1];
					ModReanimFrame w2 = jsonWaveEntry.Source[0].Frames[2];
					ModReanimFrame g0 = jsonWaveEntry.Source[1].Frames[0];
					Expect(w0.ImageId == "fx/star" && w0.X == 5f && w0.Y == -2.5f && w0.ScaleX == 1.5f && w0.ScaleY == 0.75f
						&& w0.SkewX == 3f && w0.SkewY == -4f && w0.Alpha == 0.8f && w0.Duration == 0.1f && w0.Text == null && w0.FontId == null,
						ref passed, ref failed);
					Expect(w1.Text == "Hi" && w1.FontId == "FONT_CONTINUUMBOLD14OUTLINE" && w1.ImageId == null && w1.X == 10f
						&& w1.Y == 0f && w1.ScaleX == 1f && w1.ScaleY == 1f && w1.SkewX == 0f && w1.SkewY == 0f && w1.Alpha == 1f && w1.Duration == 0.2f,
						ref passed, ref failed);
					Expect(w2.ImageId == null && w2.Text == null && w2.FontId == null && w2.X == 0f && w2.Y == 0f && w2.ScaleX == 1f && w2.ScaleY == 1f
						&& w2.SkewX == 0f && w2.SkewY == 0f && w2.Alpha == 1f && w2.Duration == 0.1f
						&& g0.ImageId == "fx/star" && g0.ScaleX == 1f && g0.Alpha == 1f && g0.Duration == 0f,
						ref passed, ref failed);

					// Multi-definition payload and defaults: name falls back to id, fps to 12.
					const string multiJson = @"{
  ""reanims"": [
    { ""id"": ""json_multi_a"", ""tracks"": [ { ""name"": ""t"", ""frames"": [ {} ] } ] },
    { ""id"": ""json_multi_b"", ""name"": ""B"", ""fps"": 24, ""tracks"": [ { ""name"": ""t"", ""frames"": [ { ""x"": 1 } ] } ] }
  ]
}";
					ModReanimDefinition[] multiJsonDefs = ModReanimRegistry.RegisterReanimFromJson(multiJson);
					Expect(multiJsonDefs.Length == 2 && multiJsonDefs[0].NamespacedId == Owner + ":json_multi_a" && multiJsonDefs[0].Name == "json_multi_a"
						&& multiJsonDefs[0].Fps == 12 && multiJsonDefs[0].JsonPath == null && multiJsonDefs[0].IsActive
						&& multiJsonDefs[1].NamespacedId == Owner + ":json_multi_b" && multiJsonDefs[1].Name == "B" && multiJsonDefs[1].Fps == 24
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("json_multi_a"), multiJsonDefs[0])
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("json_multi_b"), multiJsonDefs[1]),
						ref passed, ref failed);

					// JSON and code-built definitions produce the same snapshot and the same native engine.
					ModReanimDefinition codeBase = Make("json_code_base", 12, 0.05f, 0.15f);
					ModReanimRegistry.RegisterReanim(codeBase);
					const string equivJson = @"{
  ""id"": ""json_equiv"", ""name"": ""json_equiv"", ""fps"": 12,
  ""tracks"": [ { ""name"": ""body"", ""frames"": [
    { ""x"": 0, ""y"": 0, ""scaleX"": 1, ""scaleY"": 1, ""alpha"": 0.5, ""duration"": 0.05 },
    { ""x"": 10, ""y"": 2, ""scaleX"": 2, ""scaleY"": 1, ""alpha"": 1.5, ""duration"": 0.15 }
  ] } ]
}";
					ModReanimDefinition[] equivDefs = ModReanimRegistry.RegisterReanimFromJson(equivJson);
					ModReanimRegistry.Entry codeEntry = null, equivEntry = null;
					bool haveEngines = ModReanimRegistry.TryResolveDefinition("json_code_base", out codeEntry)
						&& ModReanimRegistry.TryResolveDefinition("json_equiv", out equivEntry);
					Expect(equivDefs.Length == 1 && equivDefs[0].IsActive && equivDefs[0].OwnerId == Owner && haveEngines
						&& SameTracks(codeEntry.Source, equivEntry.Source) && SameEngine(codeEntry.Engine, equivEntry.Engine),
						ref passed, ref failed);
					// The same JSON content targeting a code-registered active id is recognized as identical and not replaced.
					ModReanimDefinition[] sameAsCode = ModReanimRegistry.RegisterReanimFromJson(equivJson.Replace("json_equiv", "json_code_base"));
					ModReanimRegistry.Entry codeEntryAgain;
					Expect(sameAsCode.Length == 1 && ReferenceEquals(sameAsCode[0], codeBase) && codeBase.IsActive
						&& ModReanimRegistry.TryResolveDefinition("json_code_base", out codeEntryAgain) && ReferenceEquals(codeEntryAgain, codeEntry),
						ref passed, ref failed);

					// Explicit idempotent reload (reordered properties, multi wrapper, extra whitespace) keeps the live instance.
					int equivHandle = ModReanimApi.AddReanimById("json_equiv", 5, 6);
					string equivJsonCompact = "{\"reanims\":[{\"fps\":12,\"name\":\"json_equiv\",\"id\":\"json_equiv\",\"tracks\":[{\"frames\":[{\"duration\":0.05,\"alpha\":0.5,\"scaleY\":1,\"scaleX\":1,\"y\":0,\"x\":0},{\"duration\":0.15,\"alpha\":1.5,\"scaleY\":1,\"scaleX\":2,\"y\":2,\"x\":10}],\"name\":\"body\"}]}]}";
					ModReanimDefinition[] reloaded = ModReanimRegistry.RegisterReanimFromJson(equivJsonCompact);
					ModReanimRegistry.Instance equivInstance = null;
					Expect(equivHandle > 0 && reloaded.Length == 1 && ReferenceEquals(reloaded[0], equivDefs[0])
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("json_equiv"), equivDefs[0])
						&& ModReanimRegistry.TryResolveHandle(equivHandle, out equivInstance) && ReferenceEquals(equivInstance.Def, equivEntry)
						&& equivInstance.Anim.mActive,
						ref passed, ref failed);

					// Changed content under an active id is an explicit conflict: old definition and instances survive.
					string conflictJson = equivJsonCompact.Replace("\"fps\":12", "\"fps\":11");
					Expect(RejectsWith(delegate { ModReanimRegistry.RegisterReanimFromJson(conflictJson); }, "already active with a different definition")
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("json_equiv"), equivDefs[0]) && equivDefs[0].Fps == 12
						&& ModReanimApi.TryGetReanim(equivHandle, out info),
						ref passed, ref failed);

					// Owner comes only from ModContext: a colon-qualified id is rejected (even with surrounding spaces).
					Expect(RejectsWith(delegate { ModReanimRegistry.RegisterReanimFromJson("{\"id\":\"reanim_other:json_evil\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}"); }, "without ':'")
						&& RejectsWith(delegate { ModReanimRegistry.RegisterReanimFromJson("{\"id\":\" reanim_other:json_evil \",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}"); }, "without ':'")
						&& ModReanimRegistry.GetReanimById("json_evil") == null && ModReanimRegistry.GetReanimById(OtherOwner + ":json_evil") == null,
						ref passed, ref failed);

					// Dry-run validates and returns candidates without registering, resolving or touching live instances.
					const string dryJson = @"{ ""id"": ""json_dry"", ""fps"": 7, ""tracks"": [ { ""name"": ""t"", ""frames"": [ { ""x"": 3 } ] } ] }";
					ModReanimDefinition[] dry = ModReanimRegistry.RegisterReanimFromJson(dryJson, true);
					ModReanimRegistry.Entry dryEntry;
					Expect(dry.Length == 1 && dry[0].Id == "json_dry" && dry[0].NamespacedId == Owner + ":json_dry" && dry[0].OwnerId == Owner
						&& dry[0].Fps == 7 && !dry[0].IsActive && ModReanimRegistry.GetReanimById("json_dry") == null
						&& !ModReanimRegistry.TryResolveDefinition("json_dry", out dryEntry),
						ref passed, ref failed);
					ModReanimDefinition[] dryExisting = ModReanimRegistry.RegisterReanimFromJson(equivJsonCompact, true);
					Expect(dryExisting.Length == 1 && ReferenceEquals(dryExisting[0], equivDefs[0]) && ModReanimApi.TryGetReanim(equivHandle, out info),
						ref passed, ref failed);
					Expect(RejectsWith(delegate { ModReanimRegistry.RegisterReanimFromJson(conflictJson, true); }, "already active with a different definition")
						&& ModReanimApi.TryGetReanim(equivHandle, out info),
						ref passed, ref failed);
					ModReanimDefinition[] dryRegistered = ModReanimRegistry.RegisterReanimFromJson(dryJson);
					Expect(dryRegistered.Length == 1 && dryRegistered[0].IsActive && !ReferenceEquals(dryRegistered[0], dry[0]) && !dry[0].IsActive
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("json_dry"), dryRegistered[0]) && dryRegistered[0].Fps == 7,
						ref passed, ref failed);
					// Integral floats are accepted where an integer is required (fps, x/y/...).
					ModReanimDefinition[] numOk = ModReanimRegistry.RegisterReanimFromJson(RecipeJson("json_num_ok", "\"fps\":12.0," + TracksJson("{\"x\":1,\"y\":-2.0}")));
					Expect(numOk.Length == 1 && numOk[0].Fps == 12 && numOk[0].IsActive && numOk[0].Tracks[0].Frames[0].X == 1f && numOk[0].Tracks[0].Frames[0].Y == -2f,
						ref passed, ref failed);

					// ---- JSON syntax and schema errors: ArgumentException with a JSON path, nothing registered ----
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanimFromJson(null); }), ref passed, ref failed);
					Expect(Rejects(delegate { ModReanimRegistry.RegisterReanimFromJson(null, true); }), ref passed, ref failed);
					ExpectRejects(ref passed, ref failed, "payload is empty", "   ");
					ExpectRejects(ref passed, ref failed, "JSON syntax error at line", "{\"id\":\"bad_syntax\",\"tracks\":[");
					ExpectRejects(ref passed, ref failed, "unexpected content after the root JSON object", RecipeJson("bad_trailing", TracksJson("{}")) + " {}");
					ExpectRejects(ref passed, ref failed, "root must be a JSON object", "[1,2]");
					ExpectRejects(ref passed, ref failed, "root must be a JSON object", "\"hello\"");
					ExpectRejects(ref passed, ref failed, "unknown field 'extra'", "{\"id\":\"bad_root_field\",\"extra\":1," + TracksJson("{}") + "}");
					ExpectRejects(ref passed, ref failed, "unknown field 'loop'", "{\"id\":\"bad_track_field\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}],\"loop\":true}]}");
					ExpectRejects(ref passed, ref failed, "unknown field 'foo'", RecipeJson("bad_frame_field", TracksJson(FrameJson("\"foo\":1"))));
					ExpectRejects(ref passed, ref failed, "already exists", "{\"id\":\"bad_dup_prop\",\"id\":\"bad_dup_prop2\"," + TracksJson("{}") + "}");
					ExpectRejects(ref passed, ref failed, "unknown field 'id'", "{\"reanims\":[" + RecipeJson("bad_mix", TracksJson("{}")) + "],\"id\":\"bad_mix2\"," + TracksJson("{}") + "}");
					ExpectRejects(ref passed, ref failed, "expected an array", "{\"reanims\":{}}");
					ExpectRejects(ref passed, ref failed, "must contain at least one reanimation definition", "{\"reanims\":[]}");
					ExpectRejects(ref passed, ref failed, "expected a reanimation object", "{\"reanims\":[1]}");
					ExpectRejects(ref passed, ref failed, "$.id: is required", "{" + TracksJson("{}") + "}");
					ExpectRejects(ref passed, ref failed, "$.id: expected a string", "{\"id\":5," + TracksJson("{}") + "}");
					ExpectRejects(ref passed, ref failed, "$.id: must not be empty", RecipeJson("   ", TracksJson("{}")));
					ExpectRejects(ref passed, ref failed, "$.tracks: is required", "{\"id\":\"bad_no_tracks\"}");
					ExpectRejects(ref passed, ref failed, "$.tracks: expected an array of tracks", "{\"id\":\"bad_tracks_type\",\"tracks\":{}}");
					ExpectRejects(ref passed, ref failed, "$.tracks: must contain at least one track", "{\"id\":\"bad_tracks_empty\",\"tracks\":[]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0]: expected a track object", "{\"id\":\"bad_track_type\",\"tracks\":[1]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0].name: is required", "{\"id\":\"bad_track_no_name\",\"tracks\":[{\"frames\":[{}]}]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0].name: must not be empty", "{\"id\":\"bad_track_empty_name\",\"tracks\":[{\"name\":\" \",\"frames\":[{}]}]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0].frames: is required", "{\"id\":\"bad_no_frames\",\"tracks\":[{\"name\":\"t\"}]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0].frames: expected an array of frames", "{\"id\":\"bad_frames_type\",\"tracks\":[{\"name\":\"t\",\"frames\":{}}]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0].frames: must contain at least one frame", "{\"id\":\"bad_frames_empty\",\"tracks\":[{\"name\":\"t\",\"frames\":[]}]}");
					ExpectRejects(ref passed, ref failed, "$.tracks[0].frames[0]: expected a frame object", "{\"id\":\"bad_frame_type\",\"tracks\":[{\"name\":\"t\",\"frames\":[1]}]}");
					ExpectRejects(ref passed, ref failed, "frames[0].x: expected a finite number", RecipeJson("bad_x_string", TracksJson(FrameJson("\"x\":\"5\""))));
					ExpectRejects(ref passed, ref failed, "frames[0].x: expected a finite number", RecipeJson("bad_x_null", TracksJson(FrameJson("\"x\":null"))));
					ExpectRejects(ref passed, ref failed, "frames[0].x: expected a finite number", RecipeJson("bad_x_bool", TracksJson(FrameJson("\"x\":true"))));
					ExpectRejects(ref passed, ref failed, "frames[0].x: number must be finite and within float range", RecipeJson("bad_x_huge", TracksJson(FrameJson("\"x\":1e40"))));
					ExpectRejects(ref passed, ref failed, "frames[0].duration: must be >= 0", RecipeJson("bad_dur_negative", TracksJson(FrameJson("\"duration\":-0.1"))));
					ExpectRejects(ref passed, ref failed, "frames[0].duration: expected a finite number", RecipeJson("bad_dur_string", TracksJson(FrameJson("\"duration\":\"0.1\""))));
					ExpectRejects(ref passed, ref failed, "frames[0].image: expected a string", RecipeJson("bad_image_type", TracksJson(FrameJson("\"image\":5"))));
					ExpectRejects(ref passed, ref failed, "frames[0].text: expected a string", RecipeJson("bad_text_type", TracksJson(FrameJson("\"text\":true"))));
					ExpectRejects(ref passed, ref failed, "$.fps: expected an integer", RecipeJson("bad_fps_string", "\"fps\":\"12\"," + TracksJson("{}")));
					ExpectRejects(ref passed, ref failed, "$.fps: expected an integer", RecipeJson("bad_fps_frac", "\"fps\":12.5," + TracksJson("{}")));
					ExpectRejects(ref passed, ref failed, "Reanim Fps must be in (0, 240]", RecipeJson("bad_fps_zero", "\"fps\":0," + TracksJson("{}")));
					ExpectRejects(ref passed, ref failed, "Reanim Fps must be in (0, 240]", RecipeJson("bad_fps_high", "\"fps\":241," + TracksJson("{}")));
					ExpectRejects(ref passed, ref failed, "Duplicate reanim track name: body", "{\"id\":\"bad_dup_tracks\",\"tracks\":[{\"name\":\"Body\",\"frames\":[{}]},{\"name\":\"body\",\"frames\":[{}]}]}");
					ExpectRejects(ref passed, ref failed, "Reanim frame duration cannot exceed 60 seconds", RecipeJson("bad_frame_seconds", TracksJson("{\"duration\":60.1}")));
					ExpectRejects(ref passed, ref failed, "Reanim duration cannot exceed 60 seconds", RecipeJson("bad_total_seconds", TracksJson("{\"duration\":30.5},{\"duration\":30.5}")));
					ExpectRejects(ref passed, ref failed, "4096-frame timeline budget", RecipeJson("bad_budget_rate", TracksJson("{\"duration\":0.0001},{\"duration\":0.0001}")));
					StringBuilder budgetFrames = new StringBuilder();
					for (int i = 0; i < 100; i++)
					{
						if (i > 0) budgetFrames.Append(',');
						budgetFrames.Append(i == 0 ? "{\"duration\":0.001}" : "{\"duration\":0.5}");
					}
					ExpectRejects(ref passed, ref failed, "4096-frame timeline budget", RecipeJson("bad_budget_samples", TracksJson(budgetFrames.ToString())));
					StringBuilder manyTracks = new StringBuilder();
					manyTracks.Append("{\"id\":\"bad_tracks_101\",\"tracks\":[");
					for (int i = 0; i < 101; i++)
					{
						if (i > 0) manyTracks.Append(',');
						manyTracks.Append("{\"name\":\"t").Append(i).Append("\",\"frames\":[{}]}");
					}
					manyTracks.Append("]}");
					ExpectRejects(ref passed, ref failed, "more than 100 tracks", manyTracks.ToString());
					StringBuilder manyFrames = new StringBuilder();
					manyFrames.Append("{\"id\":\"bad_frames_4097\",\"tracks\":[{\"name\":\"t\",\"frames\":[");
					for (int i = 0; i < 4097; i++)
					{
						if (i > 0) manyFrames.Append(',');
						manyFrames.Append("{}");
					}
					manyFrames.Append("]}]}");
					ExpectRejects(ref passed, ref failed, "exceeds 4096 frames", manyFrames.ToString());
					// A bad recipe anywhere in a batch rejects the whole payload; duplicates inside one batch are rejected.
					ExpectRejects(ref passed, ref failed, "Reanim Fps must be in (0, 240]",
						"{\"reanims\":[" + RecipeJson("json_rollback_ok", TracksJson("{}")) + "," + RecipeJson("json_rollback_bad", "\"fps\":0," + TracksJson("{}")) + "]}");
					Expect(ModReanimRegistry.GetReanimById("json_rollback_ok") == null, ref passed, ref failed);
					ExpectRejects(ref passed, ref failed, "duplicate reanim id",
						"{\"reanims\":[" + RecipeJson("json_dup_batch", TracksJson("{}")) + "," + RecipeJson("json_dup_batch", TracksJson("{}")) + "]}");
					Expect(ModReanimRegistry.GetReanimById("json_dup_batch") == null, ref passed, ref failed);
					Expect(ModReanimRegistry.GetReanimById("bad_root_field") == null && ModReanimRegistry.GetReanimById("bad_track_field") == null
						&& ModReanimRegistry.GetReanimById("bad_frame_field") == null && ModReanimRegistry.GetReanimById("bad_frames_4097") == null
						&& ModReanimRegistry.GetReanimById("bad_tracks_101") == null && ModReanimRegistry.GetReanimById("bad_budget_rate") == null,
						ref passed, ref failed);

					// ---- explicit file loading: Mods/<owner>/art/reanim/*.json, sorted, top-level only ----
					Directory.CreateDirectory(jsonDir);
					string fileOneJson = "{\"id\":\"file_one\",\"name\":\"File One\",\"fps\":10,\"tracks\":[{\"name\":\"body\",\"frames\":[{\"x\":1,\"duration\":0.1},{\"x\":2,\"duration\":0.1}]}]}";
					string secondJson = "{\"reanims\":["
						+ "{\"id\":\"file_two\",\"tracks\":[{\"name\":\"t\",\"frames\":[{\"image\":\"fx/star\"}]}]},"
						+ "{\"id\":\"file_three\",\"fps\":8,\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}]}";
					File.WriteAllText(Path.Combine(jsonDir, "00_first.json"), fileOneJson, new UTF8Encoding(false));
					File.WriteAllText(Path.Combine(jsonDir, "10_second.json"), secondJson, new UTF8Encoding(false));
					File.WriteAllText(Path.Combine(jsonDir, "20_ignored.txt"), "{ definitely not json", new UTF8Encoding(false));
					Directory.CreateDirectory(Path.Combine(jsonDir, "sub"));
					File.WriteAllText(Path.Combine(jsonDir, "sub", "30_nested.json"), "{\"id\":\"file_nested\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}", new UTF8Encoding(false));
					Directory.CreateDirectory(otherJsonDir);
					File.WriteAllText(Path.Combine(otherJsonDir, "00_other.json"), "{\"id\":\"file_other\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}", new UTF8Encoding(false));

					ModReanimDefinition[] dryFiles = ModReanimRegistry.LoadReanimFiles(true);
					Expect(dryFiles.Length == 3 && dryFiles[0].Id == "file_one" && dryFiles[0].JsonPath == "art/reanim/00_first.json"
						&& dryFiles[1].Id == "file_two" && dryFiles[1].JsonPath == "art/reanim/10_second.json"
						&& dryFiles[2].Id == "file_three" && dryFiles[2].JsonPath == "art/reanim/10_second.json"
						&& !dryFiles[0].IsActive && !dryFiles[1].IsActive && !dryFiles[2].IsActive
						&& ModReanimRegistry.GetReanimById("file_one") == null && ModReanimRegistry.GetReanimById("file_two") == null
						&& ModReanimRegistry.GetReanimById("file_nested") == null && ModReanimRegistry.GetReanimById("file_other") == null,
						ref passed, ref failed);

					ModReanimDefinition[] loadedFiles = ModReanimRegistry.LoadReanimFiles();
					ModReanimRegistry.Entry fileOneEntry;
					Expect(loadedFiles.Length == 3 && loadedFiles[0].IsActive && ReferenceEquals(loadedFiles[0], ModReanimRegistry.GetReanimById("file_one"))
						&& loadedFiles[0].OwnerId == Owner && loadedFiles[0].NamespacedId == Owner + ":file_one" && loadedFiles[0].Name == "File One"
						&& loadedFiles[0].JsonPath == "art/reanim/00_first.json"
						&& loadedFiles[1].NamespacedId == Owner + ":file_two" && loadedFiles[1].JsonPath == "art/reanim/10_second.json" && loadedFiles[1].Name == "file_two"
						&& loadedFiles[1].Tracks[0].Frames[0].ImageId == "fx/star"
						&& loadedFiles[2].NamespacedId == Owner + ":file_three" && loadedFiles[2].Fps == 8 && loadedFiles[2].JsonPath == "art/reanim/10_second.json"
						&& ModReanimRegistry.GetReanimById("file_nested") == null && ModReanimRegistry.GetReanimById("file_other") == null
						&& ModReanimRegistry.GetReanimById(OtherOwner + ":file_other") == null,
						ref passed, ref failed);
					Expect(ModReanimRegistry.TryResolveDefinition("file_one", out fileOneEntry) && fileOneEntry.Source[0].Frames[0].X == 1f
						&& fileOneEntry.Source[0].Frames[1].X == 2f && fileOneEntry.Source[0].Frames[0].Duration == 0.1f,
						ref passed, ref failed);

					// Reloading unchanged files is idempotent, and loading the same recipe by string does not double-register or kill instances.
					int fileHandle = ModReanimApi.AddReanimById("file_one", 7, 8);
					ModReanimDefinition[] loadedAgain = ModReanimRegistry.LoadReanimFiles();
					ModReanimDefinition[] stringReload = ModReanimRegistry.RegisterReanimFromJson(fileOneJson);
					Expect(fileHandle > 0 && loadedAgain.Length == 3 && ReferenceEquals(loadedAgain[0], loadedFiles[0]) && ReferenceEquals(loadedAgain[1], loadedFiles[1])
						&& ReferenceEquals(loadedAgain[2], loadedFiles[2]) && stringReload.Length == 1 && ReferenceEquals(stringReload[0], loadedFiles[0])
						&& ModReanimApi.TryGetReanim(fileHandle, out info),
						ref passed, ref failed);

					// File loading is owner-scoped: another owner's art/reanim is never read from this context.
					using (ModContext.Activate(new ModOwner(OtherOwner, "ReanimOther", typeof(ModReanimSelfTest).Assembly)))
					{
						ModReanimDefinition[] otherFiles = ModReanimRegistry.LoadReanimFiles();
						Expect(otherFiles.Length == 1 && otherFiles[0].Id == "file_other" && otherFiles[0].OwnerId == OtherOwner
							&& otherFiles[0].NamespacedId == OtherOwner + ":file_other" && otherFiles[0].JsonPath == "art/reanim/00_other.json"
							&& otherFiles[0].IsActive && ReferenceEquals(ModReanimRegistry.GetReanimById("file_other"), otherFiles[0])
							&& ModReanimRegistry.GetReanimById("file_one") == null,
							ref passed, ref failed);
					}
					Expect(ModReanimRegistry.GetReanimById("file_other") == null && ModReanimRegistry.GetReanimById(OtherOwner + ":file_other") != null
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("file_one"), loadedFiles[0]),
						ref passed, ref failed);

					// One changed file rejects the whole directory load: earlier/later new ids stay unregistered and live instances survive.
					File.WriteAllText(Path.Combine(jsonDir, "40_new.json"), "{\"id\":\"file_new\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}", new UTF8Encoding(false));
					File.WriteAllText(Path.Combine(jsonDir, "10_second.json"), secondJson.Replace("\"fps\":8", "\"fps\":9"), new UTF8Encoding(false));
					Expect(RejectsWith(delegate { ModReanimRegistry.LoadReanimFiles(); }, "already active with a different definition")
						&& ModReanimRegistry.GetReanimById("file_new") == null && ModReanimRegistry.GetReanimById("file_three").Fps == 8
						&& ModReanimApi.TryGetReanim(fileHandle, out info),
						ref passed, ref failed);
					File.Delete(Path.Combine(jsonDir, "40_new.json"));
					File.WriteAllText(Path.Combine(jsonDir, "10_second.json"), secondJson, new UTF8Encoding(false));

					// A malformed file fails with its path and line info; valid files before it in sort order are not registered either.
					File.WriteAllText(Path.Combine(jsonDir, "45_new2.json"), "{\"id\":\"file_new2\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}", new UTF8Encoding(false));
					File.WriteAllText(Path.Combine(jsonDir, "50_bad.json"), "{\"id\":\"file_bad\",", new UTF8Encoding(false));
					Expect(RejectsWith(delegate { ModReanimRegistry.LoadReanimFiles(); }, "art/reanim/50_bad.json")
						&& ModReanimRegistry.GetReanimById("file_new2") == null && ModReanimRegistry.GetReanimById("file_bad") == null
						&& ReferenceEquals(ModReanimRegistry.GetReanimById("file_one"), loadedFiles[0]) && ModReanimApi.TryGetReanim(fileHandle, out info),
						ref passed, ref failed);
					File.Delete(Path.Combine(jsonDir, "45_new2.json"));
					File.Delete(Path.Combine(jsonDir, "50_bad.json"));

					// A file cannot register into another owner by qualifying its id.
					File.WriteAllText(Path.Combine(jsonDir, "60_evil.json"), "{\"id\":\"reanim_other:file_evil\",\"tracks\":[{\"name\":\"t\",\"frames\":[{}]}]}", new UTF8Encoding(false));
					Expect(RejectsWith(delegate { ModReanimRegistry.LoadReanimFiles(); }, "without ':'") && ModReanimRegistry.GetReanimById("file_evil") == null
						&& ModReanimRegistry.GetReanimById(OtherOwner + ":file_evil") == null,
						ref passed, ref failed);
					File.Delete(Path.Combine(jsonDir, "60_evil.json"));
					Expect(ModReanimRegistry.LoadReanimFiles().Length == 3 && ModReanimApi.TryGetReanim(equivHandle, out info) && ModReanimApi.TryGetReanim(fileHandle, out info),
						ref passed, ref failed);
				}
			}
			catch (Exception ex)
			{
				failed++;
				error = ex.GetType().Name + ": " + ex.Message;
			}
			finally
			{
				try { Cleanup(); } catch { }
				try
				{
					if (effects != null)
					{
						effects.ProcessDeleteQueue();
						if (ownsEffects) effects.EffectSystemDispose();
					}
				}
				catch { }
			}
			bool ok = failed == 0;
			theReport.AppendLine("重动画 API 自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)"
				+ (error != null ? " [" + error + "]" : (failed > 0 ? " [failed checks " + sFailedChecks + "]" : "（定义隔离与校验 / 原生时间线 / 自动回收与令牌 / 可变时长采样 / 轨道附着与清理 / JSON 配方解析、等价、幂等、dry-run 与文件加载）")));
			return ok;
		}

		private static void Cleanup()
		{
			try { ModReanimRegistry.RemoveReanimsByOwner(Owner); } catch { }
			try { ModReanimRegistry.RemoveReanimsByOwner(OtherOwner); } catch { }
			try { DeleteReanimFixtures(Owner); } catch { }
			try { DeleteReanimFixtures(OtherOwner); } catch { }
		}
	}
}
