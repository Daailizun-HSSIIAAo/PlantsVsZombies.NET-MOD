// Runtime-authored reanimations. Definitions are converted to the engine's
// native ReanimatorDefinition once, then run through the normal reanimation
// holder, update, draw and attachment pipelines. The fixed vanilla enum and
// its definition array are never modified.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public sealed class ModReanimFrame
	{
		/// <summary>Seconds to hold this frame. Zero or negative uses 1/Fps.</summary>
		public float Duration;
		public float X;
		public float Y;
		public float ScaleX = 1f;
		public float ScaleY = 1f;
		public float SkewX;
		public float SkewY;
		public float Alpha = 1f;
		/// <summary>原生图集/序列帧索引（编译/原始 legacy 格式的 f 字段）；0 为默认，负值表示隐藏该帧。JSON 配方默认 0。</summary>
		public float Frame;
		public string ImageId;
		public string Text;
		public string FontId;
	}

	public sealed class ModReanimTrackDef
	{
		public string Name = string.Empty;
		public List<ModReanimFrame> Frames = new List<ModReanimFrame>();
	}

	public sealed class ModReanimDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public int Fps = 12;
		public List<ModReanimTrackDef> Tracks = new List<ModReanimTrackDef>();
		public string JsonPath;
		public string XnbPath;
	}

	/// <summary>Snapshot returned by ModReanimApi.TryGetReanim for a live handle.</summary>
	public sealed class ModReanimInfo
	{
		public int Handle;
		public string OwnerId;
		public string ReanimId;
		public string NamespacedId;
		public bool IsAlive;
		public bool IsAttachment;
		public int RenderOrder;
		public float AnimTime;
	}

	public static class ModReanimRegistry
	{
		private const int MaxTimelineFrames = 4096;
		private const float MaxDurationSeconds = 60f;

		internal sealed class Entry
		{
			public ModReanimDefinition Def;
			public string OwnerId;
			public List<ModReanimTrackDef> Source;
			public ReanimatorDefinition Engine;
			public readonly List<Image> Images = new List<Image>();
			public string NativeFingerprint;
			public bool NativeAssetsResolved;
			public ReanimatorDefinition PackOverride;
		}

		internal sealed class Instance
		{
			public int Handle;
			public long Token;
			public Entry Def;
			public Reanimation Anim;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sEntries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<int, Instance> sInstances = new Dictionary<int, Instance>();
		private static long sNextToken;

		private static string Owner { get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; } }

		private static void Log(string theMessage)
		{
			ModDiagnostics.Log("Reanim", theMessage);
		}

		private static string Key(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return string.Empty;
			theId = theId.Trim();
			return theId.IndexOf(':') >= 0 ? theId : Owner + ":" + theId;
		}

		private static bool Finite(float theValue)
		{
			return !float.IsNaN(theValue) && !float.IsInfinity(theValue);
		}

		private static void ValidateAndSnapshot(ModReanimDefinition theDef, out string theOwner, out string theLocal, out List<ModReanimTrackDef> theSource)
		{
			string local = (theDef.Id ?? string.Empty).Trim();
			string owner = Owner;
			int colon = local.IndexOf(':');
			if (colon > 0)
			{
				owner = local.Substring(0, colon).Trim();
				local = local.Substring(colon + 1).Trim();
			}
			if (owner.Length == 0 || local.Length == 0 || local.StartsWith(":", StringComparison.Ordinal) || local.EndsWith(":", StringComparison.Ordinal) || local.IndexOf(':') >= 0)
				throw new ArgumentException("Reanim Id must be a local name or owner:local", "theDef");
			if (theDef.Fps <= 0 || theDef.Fps > 240)
				throw new ArgumentException("Reanim Fps must be in (0, 240]", "theDef");
			if (theDef.Tracks == null || theDef.Tracks.Count == 0)
				throw new ArgumentException("At least one reanim track is required", "theDef");
			if (theDef.Tracks.Count > 100)
				throw new ArgumentException("Reanim cannot contain more than 100 tracks", "theDef");

			List<ModReanimTrackDef> source = new List<ModReanimTrackDef>();
			HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			int maxCount = 0;
			bool anyExplicitDuration = false;
			for (int t = 0; t < theDef.Tracks.Count; t++)
			{
				ModReanimTrackDef track = theDef.Tracks[t];
				if (track == null) throw new ArgumentException("Reanim track cannot be null", "theDef");
				string trackName = (track.Name ?? string.Empty).Trim();
				if (trackName.Length == 0) throw new ArgumentException("Reanim track Name is required", "theDef");
				if (!names.Add(trackName)) throw new ArgumentException("Duplicate reanim track name: " + trackName, "theDef");
				if (track.Frames == null || track.Frames.Count == 0) throw new ArgumentException("Reanim track needs at least one frame: " + trackName, "theDef");
				if (track.Frames.Count > MaxTimelineFrames) throw new ArgumentException("Reanim track exceeds " + MaxTimelineFrames + " frames", "theDef");
				ModReanimTrackDef copy = new ModReanimTrackDef { Name = trackName };
				float total = 0f;
				for (int f = 0; f < track.Frames.Count; f++)
				{
					ModReanimFrame frame = track.Frames[f];
					if (frame == null) throw new ArgumentException("Reanim frame cannot be null", "theDef");
					if (!Finite(frame.Duration) || frame.Duration < 0f) throw new ArgumentException("Reanim frame Duration must be finite and >= 0", "theDef");
					if (!Finite(frame.X) || !Finite(frame.Y) || !Finite(frame.ScaleX) || !Finite(frame.ScaleY) || !Finite(frame.SkewX) || !Finite(frame.SkewY) || !Finite(frame.Alpha))
						throw new ArgumentException("Reanim frame transform values must be finite", "theDef");
					float duration = frame.Duration > 0f ? frame.Duration : 1f / theDef.Fps;
					if (duration > MaxDurationSeconds) throw new ArgumentException("Reanim frame duration cannot exceed 60 seconds", "theDef");
					total += duration;
					if (total > MaxDurationSeconds) throw new ArgumentException("Reanim duration cannot exceed 60 seconds", "theDef");
					if (frame.Duration > 0f) anyExplicitDuration = true;
					copy.Frames.Add(new ModReanimFrame
					{
						Duration = frame.Duration, X = frame.X, Y = frame.Y, ScaleX = frame.ScaleX, ScaleY = frame.ScaleY,
						SkewX = frame.SkewX, SkewY = frame.SkewY, Alpha = frame.Alpha, Frame = frame.Frame, ImageId = frame.ImageId, Text = frame.Text, FontId = frame.FontId
					});
				}
				if (track.Frames.Count > maxCount) maxCount = track.Frames.Count;
				source.Add(copy);
			}
			if (anyExplicitDuration)
			{
				double totalMax = 0.0;
				double minDuration = float.MaxValue;
				for (int t = 0; t < source.Count; t++)
				{
					double total = 0.0;
					for (int f = 0; f < source[t].Frames.Count; f++)
					{
						double duration = source[t].Frames[f].Duration > 0f ? (double)source[t].Frames[f].Duration : 1.0 / theDef.Fps;
						total += duration;
						if (duration < minDuration) minDuration = duration;
					}
					if (total > totalMax) totalMax = total;
				}
				double rate = Math.Max(60.0, Math.Max(Math.Ceiling(theDef.Fps * 2.0), Math.Ceiling(1.0 / minDuration)));
				double samples = SampleCount(totalMax, rate);
				if (rate > MaxTimelineFrames || samples > MaxTimelineFrames)
					throw new ArgumentException("Reanim frame durations are too fine for the " + MaxTimelineFrames + "-frame timeline budget", "theDef");
			}
			if (maxCount > MaxTimelineFrames) throw new ArgumentException("Reanim timeline exceeds " + MaxTimelineFrames + " frames", "theDef");
			theOwner = owner;
			theLocal = local;
			theSource = source;
		}

		// Float duration sums (0.05f + 0.15f) can sit a few ulps above an integer number
		// of samples. Snap those tiny errors so that they do not add a spurious frame
		// (and shift the engine FPS) near a boundary.
		private static double SampleCount(double theTotalSeconds, double theRate)
		{
			double exact = theTotalSeconds * theRate;
			double nearest = Math.Round(exact);
			if (Math.Abs(exact - nearest) < 1e-4) exact = nearest;
			return Math.Ceiling(exact);
		}

		/// <summary>Registers an owner-scoped native reanimation. Invalid definitions throw ArgumentException.</summary>
		public static ModReanimDefinition RegisterReanim(ModReanimDefinition theDef)
		{
			if (theDef == null) throw new ArgumentNullException("theDef");
			string owner, local;
			List<ModReanimTrackDef> source;
			ValidateAndSnapshot(theDef, out owner, out local, out source);
			theDef.OwnerId = owner;
			theDef.Id = local;
			theDef.NamespacedId = owner + ":" + local;
			theDef.IsActive = true;
			Entry entry = new Entry { Def = theDef, OwnerId = owner, Source = source };
			lock (sLock)
			{
				Entry old;
				if (sEntries.TryGetValue(theDef.NamespacedId, out old))
				{
					if (object.ReferenceEquals(old.Def, theDef)) { theDef.IsActive = true; return theDef; }
					old.Def.IsActive = false;
					KillInstancesLocked(old);
					ReleaseImagesLocked(old);
				}
				sEntries[theDef.NamespacedId] = entry;
			}
			return theDef;
		}

		// ---------------------------------------------------------------------
		// JSON recipe loading.
		//
		// A recipe maps one-to-one onto ModReanimDefinition:
		//   { "id": "wave", "name": "Wave", "fps": 12, "tracks": [
		//       { "name": "body", "frames": [
		//           { "image": "fx/star", "x": 5, "y": -2, "scaleX": 1, "scaleY": 1,
		//             "skewX": 0, "skewY": 0, "alpha": 1, "duration": 0.1 } ] } ] }
		// "text" + optional "font" make a text frame; "image" names art or a vanilla
		// atlas image. Multi-definition payloads use { "reanims": [ recipe, ... ] }.
		// The owner always comes from the current ModContext; ids are local names.
		// ---------------------------------------------------------------------
		private const int MaxJsonChars = 4 * 1024 * 1024;
		private const long MaxJsonFileBytes = 4L * 1024 * 1024;
		private const string ReanimJsonFolder = "art/reanim/";
		private static readonly string[] sJsonRecipeFields = { "id", "name", "fps", "tracks" };
		private static readonly string[] sJsonRootMultiFields = { "reanims" };
		private static readonly string[] sJsonTrackFields = { "name", "frames" };
		private static readonly string[] sJsonFrameFields = { "image", "text", "font", "x", "y", "scaleX", "scaleY", "skewX", "skewY", "alpha", "duration" };

		/// <summary>
		/// Registers one recipe ({ "id", "fps", "tracks": [...] }) or a batch ({ "reanims": [...] })
		/// for the current MOD owner and returns the active definitions in payload order.
		/// The whole payload is parsed and validated before anything is registered, so any JSON,
		/// schema, validation or active-id conflict error throws ArgumentException and leaves the
		/// registry untouched. Re-loading identical content for an active id is idempotent (the
		/// existing definition and its live instances are kept); different content for an active
		/// id is rejected until UnregisterReanim/RemoveReanimsByOwner is called (RegisterReanim
		/// keeps its explicit replace semantics). JsonPath stays null for string payloads.
		/// </summary>
		public static ModReanimDefinition[] RegisterReanimFromJson(string json)
		{
			return RegisterReanimFromJson(json, false);
		}

		/// <summary>
		/// Same as RegisterReanimFromJson(string), but dryRun=true registers nothing and does not
		/// touch live instances: new candidates are returned with IsActive=false. Existing active
		/// definitions are still conflict-checked; an identical active definition is returned as-is.
		/// </summary>
		public static ModReanimDefinition[] RegisterReanimFromJson(string json, bool dryRun)
		{
			if (json == null) throw new ArgumentNullException("json");
			string owner = Owner;
			List<JsonCandidate> candidates = ParseReanimJson(json, "Reanim JSON", null, owner);
			return RegisterJsonCandidates(candidates, dryRun);
		}

		private const long MaxXnbFileBytes = 32L * 1024 * 1024;
		private const string ReanimXnbFolder = "art/reanim/";

		private sealed class XnbCandidate
		{
			public string Owner, Local, Key, Normalized, Fingerprint;
			public ModReanimDefinition Def;
			public List<ModReanimTrackDef> Source;
			public ReanimatorDefinition Engine;
		}

		private static string Fingerprint(byte[] data)
		{
			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(data);
				return Convert.ToBase64String(hash);
			}
		}

		/// <summary>识别原生动画文件扩展（含复合后缀 .reanim.compiled）。</summary>
		private static string NativeReanimExtension(string thePath)
		{
			string lower = (thePath ?? string.Empty).Trim().ToLowerInvariant();
			if (lower.EndsWith(".reanim.compiled", StringComparison.Ordinal)) return ".reanim.compiled";
			if (lower.EndsWith(".reanim", StringComparison.Ordinal)) return ".reanim";
			if (lower.EndsWith(".xnb", StringComparison.Ordinal)) return ".xnb";
			return null;
		}

		private static string StripNativeReanimSuffix(string theFileName)
		{
			string ext = NativeReanimExtension(theFileName);
			if (ext != null && theFileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return theFileName.Substring(0, theFileName.Length - ext.Length);
			return Path.GetFileNameWithoutExtension(theFileName);
		}

		private static XnbCandidate ParseXnbCandidate(string owner, string fileName, string requestedId, string label, bool theXnbOnly = false)
		{
			string normalized = fileName.Trim().Replace('\\', '/');
			string rawId = string.IsNullOrEmpty(requestedId) ? StripNativeReanimSuffix(Path.GetFileName(normalized)) : requestedId;
			string idOwner = owner;
			string local = (rawId ?? string.Empty).Trim();
			int colon = local.IndexOf(':');
			if (colon > 0) { idOwner = local.Substring(0, colon).Trim(); local = local.Substring(colon + 1).Trim(); }
			if (idOwner.Length == 0 || local.Length == 0 || local.StartsWith(":", StringComparison.Ordinal) || local.EndsWith(":", StringComparison.Ordinal) || local.IndexOf(':') >= 0)
				throw new ArgumentException("Reanim Id must be a local name or owner:local");
			string nativeExt = NativeReanimExtension(normalized);
			if (nativeExt == null || (theXnbOnly && nativeExt != ".xnb")) throw new ArgumentException("XNB reanim requires a .xnb file: " + normalized);
			string full = ModResourceGuard.ResolveInside(idOwner, "reanim", normalized);
			if (!File.Exists(full)) throw new ArgumentException("reanim file not found: " + normalized);
			FileInfo fi = new FileInfo(full);
			if (fi.Length <= 0 || fi.Length > MaxXnbFileBytes) throw new ArgumentException("reanim file is empty or exceeds 32MB: " + normalized);
			byte[] bytes;
			try { bytes = File.ReadAllBytes(full); }
			catch (Exception ex) { throw new ArgumentException("cannot read reanim '" + normalized + "': " + ex.Message, ex); }
			ReanimatorDefinition engine;
			List<ModReanimTrackDef> source;
			try
			{
				if (nativeExt == ".xnb") ModReanimXnb.ParseNative(bytes, out engine, out source);
				else ModLegacyReanim.Parse(bytes, nativeExt, out engine, out source);
			}
			catch (Exception ex) { throw new ArgumentException("reanim '" + normalized + "': " + ex.Message, ex); }
			ModReanimDefinition def = new ModReanimDefinition
			{
				OwnerId = idOwner, Id = local, NamespacedId = idOwner + ":" + local, Name = local, Fps = Math.Max(1, (int)Math.Round((double)engine.mFPS)),
				Tracks = source, XnbPath = ReanimXnbFolder + normalized
			};
			return new XnbCandidate { Owner = idOwner, Local = local, Key = def.NamespacedId, Normalized = normalized, Fingerprint = Fingerprint(bytes), Def = def, Source = source, Engine = engine };
		}

		private static ModReanimDefinition[] RegisterXnbCandidates(List<XnbCandidate> theCandidates, bool theDryRun)
		{
			ModReanimDefinition[] results = new ModReanimDefinition[theCandidates.Count];
			lock (sLock)
			{
				HashSet<string> batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				Entry[] existing = new Entry[theCandidates.Count];
				for (int i = 0; i < theCandidates.Count; i++)
				{
					XnbCandidate c = theCandidates[i];
					if (!batch.Add(c.Key)) throw new ArgumentException("duplicate native reanim id '" + c.Key + "' in one load batch");
					Entry old;
					if (!sEntries.TryGetValue(c.Key, out old)) continue;
					if (!string.Equals(old.NativeFingerprint, c.Fingerprint, StringComparison.Ordinal))
						throw new ArgumentException("reanim '" + c.Key + "' is already active with a different definition; call UnregisterReanim or RemoveReanimsByOwner first");
					existing[i] = old;
				}
				for (int i = 0; i < theCandidates.Count; i++)
				{
					XnbCandidate c = theCandidates[i];
					if (existing[i] != null) { results[i] = existing[i].Def; continue; }
					if (theDryRun) { c.Def.IsActive = false; results[i] = c.Def; continue; }
					c.Def.IsActive = true;
					sEntries[c.Key] = new Entry { Def = c.Def, OwnerId = c.Owner, Source = c.Source, Engine = c.Engine, NativeFingerprint = c.Fingerprint };
					Log("registered native reanim " + c.Key + " file=art/reanim/" + c.Normalized);
					results[i] = c.Def;
				}
			}
			return results;
		}

		/// <summary>注册单个原生 XNB 重动画（相对 Mods/&lt;owner&gt;/art/reanim/）。采用并行通道，不写 gReanimatorDefArray。</summary>
		public static ModReanimDefinition RegisterReanimFromXnbFile(string theFileName, string theReanimId = null, bool dryRun = false)
		{
			if (string.IsNullOrWhiteSpace(theFileName)) throw new ArgumentException("XNB reanim file name is required");
			XnbCandidate c = ParseXnbCandidate(Owner, theFileName, theReanimId, "RegisterReanimFromXnbFile", true);
			return RegisterXnbCandidates(new List<XnbCandidate> { c }, dryRun)[0];
		}

		/// <summary>
		/// 注册单个重动画文件（相对 Mods/&lt;owner&gt;/art/reanim/），按扩展自动选择：
		/// .json（MOD 配方）、.xnb（原生 ReanimReader）、.reanim（社区原始 XML）、.reanim.compiled（PC DefMap 二进制，兼容裸 payload）。
		/// </summary>
		public static ModReanimDefinition RegisterReanimFromFile(string theFileName, string theReanimId = null, bool dryRun = false)
		{
			if (string.IsNullOrWhiteSpace(theFileName)) throw new ArgumentException("reanim file name is required");
			string normalized = theFileName.Trim().Replace('\\', '/');
			string lower = normalized.ToLowerInvariant();
			if (lower.EndsWith(".json", StringComparison.Ordinal))
			{
				string owner = Owner;
				string rp = Path.GetFileName(normalized);
				string full = ModResourceGuard.ResolveInside(owner, "reanim", normalized);
				if (!File.Exists(full)) throw new ArgumentException("reanim file not found: " + normalized);
				FileInfo fi = new FileInfo(full);
				if (fi.Length <= 0 || fi.Length > 4L * 1024 * 1024) throw new ArgumentException("JSON reanim file is empty or exceeds 4MB: " + normalized);
				string json = File.ReadAllText(full, Encoding.UTF8);
				List<JsonCandidate> all = ParseReanimJson(json, "Reanim JSON file 'art/reanim/" + rp + "'", null, owner);
				List<JsonCandidate> chosen = all;
				if (!string.IsNullOrEmpty(theReanimId))
				{
					string wanted = theReanimId.Trim(); int colon = wanted.IndexOf(':'); wanted = colon > 0 ? wanted.Substring(colon + 1) : wanted;
					chosen = all.FindAll(x => string.Equals(x.Local, wanted, StringComparison.OrdinalIgnoreCase));
					if (chosen.Count == 0) throw new ArgumentException("Reanim JSON file has no definition id '" + theReanimId + "': " + normalized);
				}
				else if (all.Count != 1) throw new ArgumentException("Reanim JSON file contains multiple definitions; pass the desired id or use LoadReanimFiles: " + normalized);
				return RegisterJsonCandidates(chosen, dryRun)[0];
			}
			string ext = NativeReanimExtension(normalized);
			if (ext == null) throw new ArgumentException("unsupported reanim file extension: " + normalized);
			XnbCandidate c = ParseXnbCandidate(Owner, normalized, theReanimId, "RegisterReanimFromFile", false);
			return RegisterXnbCandidates(new List<XnbCandidate> { c }, dryRun)[0];
		}

		/// <summary>扫描 Mods/&lt;owner&gt;/art/reanim/*.xnb（顶层、文件名序）并注册原生 XNB 重动画；全部校验成功后才写入注册表。</summary>
		public static ModReanimDefinition[] LoadReanimXnbFiles(bool dryRun = false)
		{
			string owner = Owner;
			string folder;
			try { folder = Path.GetDirectoryName(ModResourceGuard.ResolveInside(owner, "reanim", "probe.xnb")); }
			catch (Exception ex) { throw new ArgumentException("Reanim XNB: invalid current MOD owner: " + ex.Message, ex); }
			if (!Directory.Exists(folder)) return new ModReanimDefinition[0];
			string[] files;
			try { files = Directory.GetFiles(folder, "*.xnb", SearchOption.TopDirectoryOnly); }
			catch (Exception ex) { throw new ArgumentException("Reanim XNB: cannot enumerate art/reanim/*.xnb: " + ex.Message, ex); }
			Array.Sort(files, StringComparer.OrdinalIgnoreCase);
			List<XnbCandidate> candidates = new List<XnbCandidate>();
			for (int i = 0; i < files.Length; i++)
			{
				string name = Path.GetFileName(files[i]);
				if (!string.Equals(Path.GetExtension(name), ".xnb", StringComparison.OrdinalIgnoreCase)) continue;
				candidates.Add(ParseXnbCandidate(owner, name, null, "art/reanim/" + name, true));
			}
			return RegisterXnbCandidates(candidates, dryRun);
		}

		/// <summary>
		/// 扫描 Mods/&lt;owner&gt;/art/reanim/ 顶层原生动画文件（*.xnb、*.reanim、*.reanim.compiled，按文件名序）并原子注册。
		/// .json 配方仍由 LoadReanimFiles 加载；两者可同时使用。
		/// </summary>
		public static ModReanimDefinition[] LoadNativeReanimFiles(bool dryRun = false)
		{
			string owner = Owner;
			string folder;
			try { folder = Path.GetDirectoryName(ModResourceGuard.ResolveInside(owner, "reanim", "probe.xnb")); }
			catch (Exception ex) { throw new ArgumentException("Reanim native: invalid current MOD owner: " + ex.Message, ex); }
			if (!Directory.Exists(folder)) return new ModReanimDefinition[0];
			string[] files;
			try { files = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly); }
			catch (Exception ex) { throw new ArgumentException("Reanim native: cannot enumerate art/reanim: " + ex.Message, ex); }
			Array.Sort(files, StringComparer.OrdinalIgnoreCase);
			List<XnbCandidate> candidates = new List<XnbCandidate>();
			for (int i = 0; i < files.Length; i++)
			{
				string name = Path.GetFileName(files[i]);
				string ext = NativeReanimExtension(name);
				if (ext == null) continue;
				candidates.Add(ParseXnbCandidate(owner, name, null, "art/reanim/" + name, false));
			}
			return RegisterXnbCandidates(candidates, dryRun);
		}

		/// <summary>
		/// Explicitly loads every top-level *.json file of Mods/&lt;current owner&gt;/art/reanim/ in
		/// ordinal file-name order. Nothing calls this automatically: a MOD opts in from
		/// OnModLoaded (inside the loader's owner scope, or wrapped in ModContext.Activate).
		/// Each definition gets JsonPath = "art/reanim/&lt;file&gt;.json". The directory is
		/// all-or-nothing; a missing directory returns an empty array. Unchanged files under an
		/// active id are idempotent; changed content is a conflict error (unregister/remove first).
		/// dryRun=true validates without registering. Non-.json files and subdirectories are ignored.
		/// </summary>
		public static ModReanimDefinition[] LoadReanimFiles(bool dryRun = false)
		{
			string owner = Owner;
			string folder;
			try
			{
				folder = Path.GetDirectoryName(ModResourceGuard.ResolveInside(owner, "reanim", "probe.json"));
			}
			catch (ArgumentException ex)
			{
				throw new ArgumentException("Reanim JSON: invalid current MOD owner for art/reanim: " + ex.Message, ex);
			}
			string[] files;
			try
			{
				if (!Directory.Exists(folder)) return new ModReanimDefinition[0];
				files = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly);
			}
			catch (Exception ex)
			{
				throw new ArgumentException("Reanim JSON: cannot enumerate art/reanim/*.json: " + ex.Message, ex);
			}
			Array.Sort(files, StringComparer.OrdinalIgnoreCase);
			List<JsonCandidate> candidates = new List<JsonCandidate>();
			for (int i = 0; i < files.Length; i++)
			{
				string fileName = Path.GetFileName(files[i]);
				if (!string.Equals(Path.GetExtension(fileName), ".json", StringComparison.OrdinalIgnoreCase)) continue;
				string jsonPath = ReanimJsonFolder + fileName;
				string origin = "Reanim JSON file '" + jsonPath + "'";
				try
				{
					string full = ModResourceGuard.ResolveInside(owner, "reanim", fileName);
					FileInfo info = new FileInfo(full);
					if (!info.Exists) continue;
					if (info.Length > MaxJsonFileBytes)
						throw new ArgumentException(origin + ": file exceeds " + MaxJsonFileBytes + " bytes");
					string json = File.ReadAllText(full, Encoding.UTF8);
					candidates.AddRange(ParseReanimJson(json, origin, jsonPath, owner));
				}
				catch (ArgumentException)
				{
					throw;
				}
				catch (Exception ex)
				{
					throw new ArgumentException(origin + ": cannot read file: " + ex.Message, ex);
				}
			}
			return RegisterJsonCandidates(candidates, dryRun);
		}

		private sealed class JsonCandidate
		{
			public ModReanimDefinition Def;
			public string Origin;
			public string JsonPath;
			public string Path;
			public string Owner;
			public string Local;
			public string Key;
			public List<ModReanimTrackDef> Source;
			public Entry Existing;
		}

		private static ArgumentException JsonError(string theOrigin, string thePath, string theMessage)
		{
			return new ArgumentException(theOrigin + ": " + thePath + ": " + theMessage);
		}

		private static JObject ParseJsonObject(string theJson, string theOrigin)
		{
			if (theJson.Length == 0 || theJson.Trim().Length == 0) throw new ArgumentException(theOrigin + ": payload is empty");
			if (theJson.Length > MaxJsonChars) throw new ArgumentException(theOrigin + ": payload exceeds " + MaxJsonChars + " characters");
			JToken root;
			try
			{
				using (JsonTextReader reader = new JsonTextReader(new StringReader(theJson)))
				{
					reader.DateParseHandling = DateParseHandling.None;
					reader.FloatParseHandling = FloatParseHandling.Double;
					reader.MaxDepth = 16;
					// Read one root token only, then verify no second value trails it (a plain JsonTextReader
					// would instead throw its own "Additional text encountered" reader error).
					reader.SupportMultipleContent = true;
					JsonLoadSettings settings = new JsonLoadSettings
					{
						DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
						CommentHandling = CommentHandling.Ignore,
						LineInfoHandling = LineInfoHandling.Ignore
					};
					root = JToken.ReadFrom(reader, settings);
					while (reader.Read())
					{
						if (reader.TokenType != JsonToken.Comment)
							throw JsonError(theOrigin, "$", "unexpected content after the root JSON object");
					}
				}
			}
			catch (JsonReaderException ex)
			{
				throw new ArgumentException(theOrigin + ": JSON syntax error at line " + ex.LineNumber + ", position " + ex.LinePosition + ": " + ex.Message, ex);
			}
			catch (JsonException ex)
			{
				throw new ArgumentException(theOrigin + ": JSON error: " + ex.Message, ex);
			}
			catch (ArgumentException)
			{
				throw;
			}
			catch (Exception ex)
			{
				throw new ArgumentException(theOrigin + ": cannot parse JSON: " + ex.Message, ex);
			}
			JObject obj = root as JObject;
			if (obj == null) throw JsonError(theOrigin, "$", "root must be a JSON object");
			return obj;
		}

		private static List<JsonCandidate> ParseReanimJson(string theJson, string theOrigin, string theJsonPath, string theOwner)
		{
			JObject root = ParseJsonObject(theJson, theOrigin);
			List<JsonCandidate> candidates = new List<JsonCandidate>();
			JToken reanimsToken;
			if (root.TryGetValue("reanims", out reanimsToken))
			{
				RejectUnknownFields(root, "$", theOrigin, sJsonRootMultiFields);
				if (reanimsToken.Type != JTokenType.Array)
					throw JsonError(theOrigin, "$.reanims", "expected an array of reanimation objects");
				JArray array = (JArray)reanimsToken;
				if (array.Count == 0) throw JsonError(theOrigin, "$.reanims", "must contain at least one reanimation definition");
				for (int i = 0; i < array.Count; i++)
				{
					string path = "$.reanims[" + i + "]";
					JObject obj = array[i] as JObject;
					if (obj == null) throw JsonError(theOrigin, path, "expected a reanimation object");
					candidates.Add(ParseReanimRecipe(obj, path, theOrigin, theJsonPath, theOwner));
				}
			}
			else
			{
				candidates.Add(ParseReanimRecipe(root, "$", theOrigin, theJsonPath, theOwner));
			}
			return candidates;
		}

		private static JsonCandidate ParseReanimRecipe(JObject theObj, string thePath, string theOrigin, string theJsonPath, string theOwner)
		{
			RejectUnknownFields(theObj, thePath, theOrigin, sJsonRecipeFields);
			string id = ReadRequiredString(theObj, "id", thePath, theOrigin).Trim();
			if (id.Length == 0) throw JsonError(theOrigin, thePath + ".id", "must not be empty");
			if (id.IndexOf(':') >= 0)
				throw JsonError(theOrigin, thePath + ".id", "must be a local id without ':' (the MOD owner is taken from the current ModContext)");
			string name = ReadOptionalString(theObj, "name", thePath, theOrigin);
			if (name == null || name.Trim().Length == 0) name = id;
			int fps = ReadOptionalInt(theObj, "fps", thePath, theOrigin, 12);
			JToken tracksToken;
			if (!theObj.TryGetValue("tracks", out tracksToken)) throw JsonError(theOrigin, thePath + ".tracks", "is required");
			if (tracksToken.Type != JTokenType.Array) throw JsonError(theOrigin, thePath + ".tracks", "expected an array of tracks");
			JArray tracksArray = (JArray)tracksToken;
			if (tracksArray.Count == 0) throw JsonError(theOrigin, thePath + ".tracks", "must contain at least one track");
			List<ModReanimTrackDef> tracks = new List<ModReanimTrackDef>(tracksArray.Count);
			for (int t = 0; t < tracksArray.Count; t++)
			{
				string trackPath = thePath + ".tracks[" + t + "]";
				JObject trackObj = tracksArray[t] as JObject;
				if (trackObj == null) throw JsonError(theOrigin, trackPath, "expected a track object");
				RejectUnknownFields(trackObj, trackPath, theOrigin, sJsonTrackFields);
				string trackName = ReadRequiredString(trackObj, "name", trackPath, theOrigin);
				if (trackName.Trim().Length == 0) throw JsonError(theOrigin, trackPath + ".name", "must not be empty");
				JToken framesToken;
				if (!trackObj.TryGetValue("frames", out framesToken)) throw JsonError(theOrigin, trackPath + ".frames", "is required");
				if (framesToken.Type != JTokenType.Array) throw JsonError(theOrigin, trackPath + ".frames", "expected an array of frames");
				JArray framesArray = (JArray)framesToken;
				if (framesArray.Count == 0) throw JsonError(theOrigin, trackPath + ".frames", "must contain at least one frame");
				List<ModReanimFrame> frames = new List<ModReanimFrame>(framesArray.Count);
				for (int f = 0; f < framesArray.Count; f++)
				{
					string framePath = trackPath + ".frames[" + f + "]";
					JObject frameObj = framesArray[f] as JObject;
					if (frameObj == null) throw JsonError(theOrigin, framePath, "expected a frame object");
					RejectUnknownFields(frameObj, framePath, theOrigin, sJsonFrameFields);
					ModReanimFrame frame = new ModReanimFrame();
					frame.ImageId = ReadOptionalString(frameObj, "image", framePath, theOrigin);
					frame.Text = ReadOptionalString(frameObj, "text", framePath, theOrigin);
					frame.FontId = ReadOptionalString(frameObj, "font", framePath, theOrigin);
					frame.X = ReadOptionalFloat(frameObj, "x", framePath, theOrigin, 0f);
					frame.Y = ReadOptionalFloat(frameObj, "y", framePath, theOrigin, 0f);
					frame.ScaleX = ReadOptionalFloat(frameObj, "scaleX", framePath, theOrigin, 1f);
					frame.ScaleY = ReadOptionalFloat(frameObj, "scaleY", framePath, theOrigin, 1f);
					frame.SkewX = ReadOptionalFloat(frameObj, "skewX", framePath, theOrigin, 0f);
					frame.SkewY = ReadOptionalFloat(frameObj, "skewY", framePath, theOrigin, 0f);
					frame.Alpha = ReadOptionalFloat(frameObj, "alpha", framePath, theOrigin, 1f);
					frame.Duration = ReadOptionalFloat(frameObj, "duration", framePath, theOrigin, 0f);
					if (frame.Duration < 0f) throw JsonError(theOrigin, framePath + ".duration", "must be >= 0");
					frames.Add(frame);
				}
				tracks.Add(new ModReanimTrackDef { Name = trackName, Frames = frames });
			}
			ModReanimDefinition def = new ModReanimDefinition { Id = id, Name = name, Fps = fps, Tracks = tracks, JsonPath = theJsonPath };
			JsonCandidate candidate = new JsonCandidate { Def = def, Origin = theOrigin, JsonPath = theJsonPath, Path = thePath };
			string validatedOwner, local;
			List<ModReanimTrackDef> source;
			try
			{
				ValidateAndSnapshot(def, out validatedOwner, out local, out source);
			}
			catch (ArgumentException ex)
			{
				throw JsonError(theOrigin, thePath + " (id '" + id + "')", ex.Message);
			}
			candidate.Owner = validatedOwner;
			candidate.Local = local;
			candidate.Key = validatedOwner + ":" + local;
			candidate.Source = source;
			return candidate;
		}

		private static void RejectUnknownFields(JObject theObj, string thePath, string theOrigin, string[] theAllowed)
		{
			foreach (JProperty property in theObj.Properties())
			{
				bool known = false;
				for (int i = 0; i < theAllowed.Length; i++)
				{
					if (string.Equals(property.Name, theAllowed[i], StringComparison.Ordinal)) { known = true; break; }
				}
				if (!known)
					throw JsonError(theOrigin, thePath, "unknown field '" + property.Name + "' (allowed: " + string.Join(", ", theAllowed) + ")");
			}
		}

		private static string ReadRequiredString(JObject theObj, string theKey, string thePath, string theOrigin)
		{
			JToken token;
			if (!theObj.TryGetValue(theKey, out token) || token.Type == JTokenType.Null)
				throw JsonError(theOrigin, thePath + "." + theKey, "is required");
			if (token.Type != JTokenType.String)
				throw JsonError(theOrigin, thePath + "." + theKey, "expected a string");
			return token.Value<string>();
		}

		private static string ReadOptionalString(JObject theObj, string theKey, string thePath, string theOrigin)
		{
			JToken token;
			if (!theObj.TryGetValue(theKey, out token) || token.Type == JTokenType.Null) return null;
			if (token.Type != JTokenType.String)
				throw JsonError(theOrigin, thePath + "." + theKey, "expected a string");
			return token.Value<string>();
		}

		private static float ReadOptionalFloat(JObject theObj, string theKey, string thePath, string theOrigin, float theDefault)
		{
			JToken token;
			if (!theObj.TryGetValue(theKey, out token)) return theDefault;
			return ParseJsonFloat(token, thePath + "." + theKey, theOrigin);
		}

		private static float ParseJsonFloat(JToken theToken, string thePath, string theOrigin)
		{
			if (theToken.Type != JTokenType.Integer && theToken.Type != JTokenType.Float)
				throw JsonError(theOrigin, thePath, "expected a finite number");
			double value;
			try
			{
				value = theToken.Value<double>();
			}
			catch
			{
				throw JsonError(theOrigin, thePath, "number is out of range");
			}
			if (double.IsNaN(value) || double.IsInfinity(value) || value > float.MaxValue || value < float.MinValue)
				throw JsonError(theOrigin, thePath, "number must be finite and within float range");
			float result = (float)value;
			if (float.IsNaN(result) || float.IsInfinity(result))
				throw JsonError(theOrigin, thePath, "number must be finite and within float range");
			return result;
		}

		private static int ReadOptionalInt(JObject theObj, string theKey, string thePath, string theOrigin, int theDefault)
		{
			JToken token;
			if (!theObj.TryGetValue(theKey, out token)) return theDefault;
			string fieldPath = thePath + "." + theKey;
			if (token.Type == JTokenType.Integer)
			{
				try
				{
					long value = token.Value<long>();
					if (value >= int.MinValue && value <= int.MaxValue) return (int)value;
				}
				catch
				{
				}
				throw JsonError(theOrigin, fieldPath, "expected an integer in Int32 range");
			}
			if (token.Type == JTokenType.Float)
			{
				double value = ParseJsonFloat(token, fieldPath, theOrigin);
				if (Math.Floor(value) != value || value < int.MinValue || value > int.MaxValue)
					throw JsonError(theOrigin, fieldPath, "expected an integer");
				return (int)value;
			}
			throw JsonError(theOrigin, fieldPath, "expected an integer");
		}

		private static ModReanimDefinition[] RegisterJsonCandidates(List<JsonCandidate> theCandidates, bool theDryRun)
		{
			ModReanimDefinition[] results = new ModReanimDefinition[theCandidates.Count];
			lock (sLock)
			{
				Dictionary<string, JsonCandidate> batch = new Dictionary<string, JsonCandidate>(StringComparer.OrdinalIgnoreCase);
				for (int i = 0; i < theCandidates.Count; i++)
				{
					JsonCandidate candidate = theCandidates[i];
					JsonCandidate first;
					if (batch.TryGetValue(candidate.Key, out first))
						throw JsonError(candidate.Origin, candidate.Path + ".id", "duplicate reanim id '" + candidate.Key + "' in one load batch (already defined at " + first.Origin + " " + first.Path + ")");
					batch[candidate.Key] = candidate;
					Entry old;
					if (!sEntries.TryGetValue(candidate.Key, out old)) continue;
					if (!string.IsNullOrEmpty(old.Def.JsonPath) && !string.IsNullOrEmpty(candidate.JsonPath)
						&& !string.Equals(old.Def.JsonPath, candidate.JsonPath, StringComparison.OrdinalIgnoreCase))
						throw JsonError(candidate.Origin, candidate.Path + ".id", "reanim '" + candidate.Key + "' is already active from '" + old.Def.JsonPath + "'; unregister it before loading the same id from another file");
					if (!SameReanimContent(old, candidate.Def, candidate.Source))
						throw JsonError(candidate.Origin, candidate.Path + ".id", "reanim '" + candidate.Key + "' is already active with a different definition; call UnregisterReanim or RemoveReanimsByOwner first (or use RegisterReanim to replace it explicitly)");
					candidate.Existing = old;
				}
				for (int i = 0; i < theCandidates.Count; i++)
				{
					JsonCandidate candidate = theCandidates[i];
					if (candidate.Existing != null) { results[i] = candidate.Existing.Def; continue; }
					ModReanimDefinition def = candidate.Def;
					def.OwnerId = candidate.Owner;
					def.Id = candidate.Local;
					def.NamespacedId = candidate.Key;
					def.JsonPath = candidate.JsonPath;
					if (theDryRun)
					{
						def.IsActive = false;
						results[i] = def;
						continue;
					}
					def.IsActive = true;
					sEntries[candidate.Key] = new Entry { Def = def, OwnerId = candidate.Owner, Source = candidate.Source };
					results[i] = def;
				}
			}
			return results;
		}

		private static bool SameReanimContent(Entry theExisting, ModReanimDefinition theDef, List<ModReanimTrackDef> theSource)
		{
			ModReanimDefinition active = theExisting.Def;
			if (active.Fps != theDef.Fps) return false;
			if (!string.Equals(active.Name ?? string.Empty, theDef.Name ?? string.Empty, StringComparison.Ordinal)) return false;
			List<ModReanimTrackDef> left = theExisting.Source;
			if (left.Count != theSource.Count) return false;
			for (int t = 0; t < left.Count; t++)
			{
				ModReanimTrackDef a = left[t], b = theSource[t];
				if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
				if (a.Frames.Count != b.Frames.Count) return false;
				for (int f = 0; f < a.Frames.Count; f++)
				{
					ModReanimFrame p = a.Frames[f], q = b.Frames[f];
					if (p.Duration != q.Duration || p.X != q.X || p.Y != q.Y || p.ScaleX != q.ScaleX || p.ScaleY != q.ScaleY
						|| p.SkewX != q.SkewX || p.SkewY != q.SkewY || p.Alpha != q.Alpha) return false;
					if (!string.Equals(p.ImageId ?? string.Empty, q.ImageId ?? string.Empty, StringComparison.Ordinal)) return false;
					if (!string.Equals(p.Text ?? string.Empty, q.Text ?? string.Empty, StringComparison.Ordinal)) return false;
					if (!string.Equals(p.FontId ?? string.Empty, q.FontId ?? string.Empty, StringComparison.Ordinal)) return false;
				}
			}
			return true;
		}

		public static ModReanimDefinition GetReanimById(string reanimId)
		{
			ModReanimDefinition result;
			TryGetReanimById(reanimId, out result);
			return result;
		}

		public static bool TryGetReanimById(string reanimId, out ModReanimDefinition theDef)
		{
			theDef = null;
			string key = Key(reanimId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry e;
				if (sEntries.TryGetValue(key, out e)) { theDef = e.Def; return true; }
			}
			return false;
		}

		public static bool UnregisterReanim(string reanimId)
		{
			string key = Key(reanimId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				Entry old;
				if (!sEntries.TryGetValue(key, out old)) return false;
				sEntries.Remove(key);
				old.Def.IsActive = false;
				KillInstancesLocked(old);
				ReleaseImagesLocked(old);
				return true;
			}
		}

		public static void RemoveReanimsByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> pair in sEntries)
					if (string.Equals(pair.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) keys.Add(pair.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry old = sEntries[keys[i]];
					sEntries.Remove(keys[i]);
					old.Def.IsActive = false;
					KillInstancesLocked(old);
					ReleaseImagesLocked(old);
				}
			}
		}

		internal static int CreateInstance(Entry theEntry, float theX, float theY, int theRenderOrder, bool theAttach, Reanimation theParent, ReanimatorTrackInstance theParentTrack, float theOffsetX, float theOffsetY, float theScaleX = 1f, float theScaleY = 1f, float theRotationRadians = 0f)
		{
			ReanimationHolder holder = EffectSystem.gEffectSystem != null ? EffectSystem.gEffectSystem.mReanimationHolder : null;
			if (holder == null)
			{
				Log("native reanimation holder is not ready");
				return 0;
			}
			long token = ++sNextToken;
			if (token <= 0 || token > int.MaxValue) { sNextToken = 0; token = ++sNextToken; }
			int handle = (int)token;
			Reanimation anim = null;
			try
			{
				anim = holder.AllocModReanimation(theX, theY, theRenderOrder, theEntry.PackOverride ?? theEntry.Engine, token);
				if (anim == null) return 0;
				if (theAttach)
				{
					AttachEffect attached = GlobalMembersAttachment.AttachReanim(ref theParentTrack.mAttachmentID, anim, theOffsetX, theOffsetY);
					if (attached != null && ((Math.Abs(theScaleX - 1f) > 0.0001f) || (Math.Abs(theScaleY - 1f) > 0.0001f) || Math.Abs(theRotationRadians) > 0.0001f))
					{
						TodCommon.TodScaleRotateTransformMatrix(ref attached.mOffset.mMatrix, theOffsetX, theOffsetY, theRotationRadians, Math.Abs(theScaleX) > 0.0001f ? theScaleX : 1f, Math.Abs(theScaleY) > 0.0001f ? theScaleY : 1f);
					}
					if (!anim.mIsAttachment) return 0;
				}
			}
			catch (Exception ex)
			{
				if (anim != null) { try { anim.ReanimationDie(); } catch { } }
				Log("failed to instantiate '" + theEntry.Def.NamespacedId + "': " + ex.Message);
				return 0;
			}
			sInstances[handle] = new Instance { Handle = handle, Token = token, Def = theEntry, Anim = anim };
			return handle;
		}

		private static bool AliveLocked(Instance theInstance)
		{
			if (theInstance == null || theInstance.Anim == null) return false;
			Reanimation anim = theInstance.Anim;
			return anim.mModToken == theInstance.Token && anim.mActive && !anim.mDead;
		}

		internal static bool TryResolveHandle(int theHandle, out Instance theInstance)
		{
			theInstance = null;
			lock (sLock)
			{
				Instance instance;
				if (!sInstances.TryGetValue(theHandle, out instance)) return false;
				if (!AliveLocked(instance)) { sInstances.Remove(theHandle); return false; }
				theInstance = instance;
				return true;
			}
		}

		internal static bool TryResolveDefinition(string theReanimId, out Entry theEntry)
		{
			theEntry = null;
			string key = Key(theReanimId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				if (!sEntries.TryGetValue(key, out theEntry)) return false;
				if (theEntry.Engine == null && !BuildEngineLocked(theEntry)) { theEntry = null; return false; }
				ReanimatorDefinition packEngine;
				if (Lawn.ResourcePacks.ResourcePackManager.TryGetReanim(theEntry.OwnerId + ":reanim/" + theEntry.Def.Id, out packEngine)) theEntry.PackOverride = packEngine;
				else theEntry.PackOverride = null;
				if (!theEntry.NativeAssetsResolved && !string.IsNullOrEmpty(theEntry.Def.XnbPath))
				{
					theEntry.NativeAssetsResolved = ResolveNativeAssets(theEntry);
				}
				return true;
			}
		}

		/// <summary>原生 XNB 读取后解析帧图像/字体：MOD 美术与字体优先，其余走引擎原版资源；不触碰固定重动画类型表。</summary>
		private static bool ResolveNativeAssets(Entry theEntry)
		{
			bool allResolved = true;
			try
			{
				ReanimatorDefinition engine = theEntry.Engine;
				if (engine == null || engine.mTracks == null) return false;
				Dictionary<string, Image> imageCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
				Dictionary<string, Font> fontCache = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
				int count = Math.Min((int)engine.mTrackCount, engine.mTracks.Length);
				for (int t = 0; t < count; t++)
				{
					ReanimatorTrack track = engine.mTracks[t];
					if (track == null || track.mTransforms == null) continue;
					int frames = Math.Min((int)track.mTransformCount, track.mTransforms.Length);
					for (int f = 0; f < frames; f++)
					{
						ReanimatorTransform tx = track.mTransforms[f];
						if (tx == null) continue;
						if (!string.IsNullOrEmpty(tx.mImageName))
						{
							Image img;
							if (!imageCache.TryGetValue(tx.mImageName, out img))
							{
								if (tx.mImageName.StartsWith("IMAGE_", StringComparison.OrdinalIgnoreCase))
								{
									try { img = AtlasResources.GetImageInAtlasById(AtlasResources.GetAtlasIdByStringId(tx.mImageName)); } catch { }
								}
								if (img == null) img = ModArtRegistry.AcquireImageForOwner(tx.mImageName, theEntry.OwnerId);
								imageCache[tx.mImageName] = img;
								if (img != null) theEntry.Images.Add(img);
								else { allResolved = false; }
							}
							if (img == null) allResolved = false;
							tx.mImage = img;
						}
						if (!string.IsNullOrEmpty(tx.mFontName))
						{
							Font font;
							if (!fontCache.TryGetValue(tx.mFontName, out font))
							{
								string fn = tx.mFontName;
								if (fn.IndexOf(':') < 0 && ModFontRegistry.TryGetFontDefinition(theEntry.OwnerId + ":" + fn, out ModFontDefinition ownerFont) && ownerFont != null) fn = ownerFont.NamespacedId;
								try { font = ModRendering.ResolveFont(fn); } catch { }
								fontCache[tx.mFontName] = font;
								if (font == null) { allResolved = false; Log("native XNB font unresolved: " + tx.mFontName + " (" + theEntry.Def.NamespacedId + ")"); }
							}
							if (font != null) tx.mFont = font; else allResolved = false;
						}
					}
				}
			}
			catch (Exception ex) { Log("native XNB asset resolution failed for " + theEntry.Def.NamespacedId + ": " + ex.Message); return false; }
			return allResolved;
		}

		internal static bool RemoveInstance(int theHandle, Instance theInstance)
		{
			lock (sLock)
			{
				Instance current;
				if (sInstances.TryGetValue(theHandle, out current) && ReferenceEquals(current, theInstance))
				{
					sInstances.Remove(theHandle);
					return true;
				}
			}
			return false;
		}

		private static void KillInstancesLocked(Entry theEntry)
		{
			List<int> handles = new List<int>();
			foreach (KeyValuePair<int, Instance> pair in sInstances)
				if (ReferenceEquals(pair.Value.Def, theEntry)) handles.Add(pair.Key);
			for (int i = 0; i < handles.Count; i++)
			{
				Instance instance = sInstances[handles[i]];
				sInstances.Remove(handles[i]);
				// 自然播完回池的旧实例即使仍保存同一对象引用，Token 已不再匹配；只能清理旧登记，绝不能杀死复用该池对象的新动画。
				if (!AliveLocked(instance)) continue;
				try { if (instance.Anim != null) instance.Anim.ReanimationDie(); } catch { }
			}
		}

		private static void ReleaseImagesLocked(Entry theEntry)
		{
			for (int i = 0; i < theEntry.Images.Count; i++)
			{
				try { ModArtRegistry.ReleaseParticleImage(theEntry.Images[i]); } catch { }
			}
			theEntry.Images.Clear();
		}

		// Converts the public, editable description into the engine's transform
		// grid. Uniform frame timing is mapped one-to-one. Variable durations are
		// sampled at a rate that preserves the shortest frame, because the native
		// timeline advances transforms at a uniform rate.
		private static bool BuildEngineLocked(Entry theEntry)
		{
			try
			{
				ModReanimDefinition def = theEntry.Def;
				List<ModReanimTrackDef> source = theEntry.Source;
				int count = 0;
				int maxSource = 0;
				bool explicitDuration = false;
				double minDuration = float.MaxValue;
				double maxTotal = 0.0;
				for (int t = 0; t < source.Count; t++)
				{
					double total = 0.0;
					if (source[t].Frames.Count > maxSource) maxSource = source[t].Frames.Count;
					for (int f = 0; f < source[t].Frames.Count; f++)
					{
						double d = source[t].Frames[f].Duration;
						if (d > 0f) explicitDuration = true; else d = 1.0 / def.Fps;
						if (d < minDuration) minDuration = d;
						total += d;
					}
					if (total > maxTotal) maxTotal = total;
				}
				float engineFps = def.Fps;
				if (!explicitDuration)
				{
					count = maxSource;
					if (count < 1 || count > MaxTimelineFrames) throw new ArgumentException("Reanim timeline is empty or too large");
				}
				else
				{
					double rate = Math.Max(60.0, Math.Max(Math.Ceiling(def.Fps * 2.0), Math.Ceiling(1.0 / minDuration)));
					double samples = SampleCount(maxTotal, rate);
					if (rate > MaxTimelineFrames || samples > MaxTimelineFrames || samples < 1.0) throw new ArgumentException("Reanim sampled timeline exceeds budget");
					count = (int)samples;
					engineFps = (float)(count / maxTotal);
				}

				Dictionary<string, Image> images = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
				Dictionary<string, Font> fonts = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
				ReanimatorDefinition engine = new ReanimatorDefinition();
				engine.mFPS = engineFps;
				engine.mTracks = new ReanimatorTrack[source.Count];
				engine.mTrackCount = (short)source.Count;
				for (int t = 0; t < source.Count; t++)
				{
					ModReanimTrackDef track = source[t];
					ReanimatorTrack engineTrack = new ReanimatorTrack(track.Name, count);
					double elapsed = 0.0;
					int current = 0;
					double[] cumulative = new double[track.Frames.Count];
					for (int f = 0; f < track.Frames.Count; f++)
					{
						double d = track.Frames[f].Duration > 0f ? (double)track.Frames[f].Duration : 1.0 / def.Fps;
						elapsed += d;
						cumulative[f] = elapsed;
					}
					for (int i = 0; i < count; i++)
					{
						if (!explicitDuration)
						{
							current = Math.Min(i, track.Frames.Count - 1);
						}
						else
						{
							double tSec = ((double)i + 0.5) / count * maxTotal;
							current = track.Frames.Count - 1;
							for (int f = 0; f < cumulative.Length; f++)
							{
								if (tSec < cumulative[f]) { current = f; break; }
							}
						}
						engineTrack.mTransforms[i] = BuildTransform(track.Frames[current], theEntry, images, fonts);
					}
					engine.mTracks[t] = engineTrack;
				}
				theEntry.Engine = engine;
				return true;
			}
			catch (Exception ex)
			{
				Log("failed to build '" + theEntry.Def.NamespacedId + "': " + ex.Message);
				return false;
			}
		}

		private static ReanimatorTransform BuildTransform(ModReanimFrame theFrame, Entry theEntry, Dictionary<string, Image> theImages, Dictionary<string, Font> theFonts)
		{
			ReanimatorTransform tx = new ReanimatorTransform();
			tx.mTransX = theFrame.X;
			tx.mTransY = theFrame.Y;
			tx.mSkewX = theFrame.SkewX;
			tx.mSkewY = theFrame.SkewY;
			tx.mScaleX = theFrame.ScaleX;
			tx.mScaleY = theFrame.ScaleY;
			tx.mAlpha = theFrame.Alpha;
			tx.mSkewXCos = (float)Math.Cos((double)(tx.mSkewX * -(double)TodCommon.DEG_TO_RAD));
			tx.mSkewXSin = (float)Math.Sin((double)(tx.mSkewX * -(double)TodCommon.DEG_TO_RAD));
			tx.mSkewYCos = (float)Math.Cos((double)(tx.mSkewY * -(double)TodCommon.DEG_TO_RAD));
			tx.mSkewYSin = (float)Math.Sin((double)(tx.mSkewY * -(double)TodCommon.DEG_TO_RAD));
			string imageId = (theFrame.ImageId ?? string.Empty).Trim();
			string text = theFrame.Text ?? string.Empty;
			if (imageId.Length > 0)
			{
				Image image;
				if (!theImages.TryGetValue(imageId, out image))
				{
					image = ModArtRegistry.AcquireParticleImage(imageId);
					theImages[imageId] = image;
					if (image != null) theEntry.Images.Add(image);
				}
				tx.mImage = image;
			}
			if (text.Length > 0)
			{
				string fontId = string.IsNullOrEmpty(theFrame.FontId) ? "FONT_CONTINUUMBOLD14OUTLINE" : theFrame.FontId;
				Font font;
				if (!theFonts.TryGetValue(fontId, out font))
				{
					font = ModRendering.ResolveFont(fontId);
					theFonts[fontId] = font;
				}
				tx.mFont = font;
				tx.mText = text;
			}
			bool hasVisual = tx.mImage != null || (tx.mFont != null && tx.mText.Length > 0);
			if (!hasVisual) tx.mFrame = -1f;
			else tx.mFrame = theFrame.Frame;
			return tx;
		}

		internal static string[] GetDefinitionTrackNames(Entry theEntry)
		{
			string[] names = new string[theEntry.Source.Count];
			for (int i = 0; i < names.Length; i++) names[i] = theEntry.Source[i].Name;
			return names;
		}

		/// <summary>资源包优先级/启用变化：清除 MOD 重动画覆盖缓存并结束受覆盖影响的旧实例（下次播放使用新包内容）。</summary>
		internal static void OnResourcePacksChanged()
		{
			lock (sLock)
			{
				foreach (Entry e in sEntries.Values)
				{
					if (e == null || e.PackOverride == null) { if (e != null) e.PackOverride = null; continue; }
					KillInstancesLocked(e);
					e.PackOverride = null;
				}
			}
		}

		/// <summary>资源包文件（原生 XNB 或 JSON 配方）→ 独立引擎定义，不进入 MOD 注册表。</summary>
		internal static ReanimatorDefinition BuildResourcePackReanim(byte[] theBytes, string theExtension, string theLogicalId)
		{
			if (theBytes == null || theBytes.Length == 0) throw new ArgumentException("empty reanimation resource: " + theLogicalId);
			if (string.Equals(theExtension, ".xnb", StringComparison.OrdinalIgnoreCase))
			{
				ReanimatorDefinition engine; List<ModReanimTrackDef> source;
				ModReanimXnb.ParseNative(theBytes, out engine, out source);
				return engine;
			}
			if (ModLegacyReanim.IsLegacyExtension(theExtension))
			{
				ReanimatorDefinition engine; List<ModReanimTrackDef> source;
				ModLegacyReanim.Parse(theBytes, theExtension, out engine, out source);
				return engine;
			}
			if (!string.Equals(theExtension, ".json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("unsupported reanimation resource extension: " + theExtension);
			string json = Encoding.UTF8.GetString(theBytes);
			List<JsonCandidate> candidates = ParseReanimJson(json, "ResourcePack " + theLogicalId, null, "pvz");
			if (candidates.Count == 0) throw new ArgumentException("resource pack reanimation JSON has no definitions");
			JsonCandidate c = candidates[0];
			Entry entry = new Entry { Def = c.Def, OwnerId = "pvz", Source = c.Source };
			if (!BuildEngineLocked(entry)) throw new ArgumentException("resource pack reanimation build failed: " + theLogicalId);
			return entry.Engine;
		}
	}

	public static class ModReanimApi
	{
		private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		public static int AddReanimById(string reanimId, int x, int y, int renderOrder = 0)
		{
			ModReanimRegistry.Entry entry;
			if (!ModReanimRegistry.TryResolveDefinition(reanimId, out entry)) return 0;
			return ModReanimRegistry.CreateInstance(entry, x, y, renderOrder, false, null, null, 0f, 0f);
		}

		public static bool TryGetReanim(int handle, out ModReanimInfo info)
		{
			info = null;
			ModReanimRegistry.Instance instance;
			if (!ModReanimRegistry.TryResolveHandle(handle, out instance)) return false;
			Reanimation anim = instance.Anim;
			info = new ModReanimInfo
			{
				Handle = instance.Handle, OwnerId = instance.Def.OwnerId, ReanimId = instance.Def.Def.Id,
				NamespacedId = instance.Def.Def.NamespacedId, IsAlive = true, IsAttachment = anim.mIsAttachment,
				RenderOrder = anim.mRenderOrder, AnimTime = anim.mAnimTime
			};
			return true;
		}

		public static bool KillReanim(int handle)
		{
			ModReanimRegistry.Instance instance;
			if (!ModReanimRegistry.TryResolveHandle(handle, out instance)) return false;
			if (!ModReanimRegistry.RemoveInstance(handle, instance)) return false;
			try { instance.Anim.ReanimationDie(); return true; }
			catch { return false; }
		}

		public static bool AttachReanimToTrackById(object parentEntity, string trackName, string reanimId, int dx = 0, int dy = 0)
		{
			try
			{
				if (parentEntity == null || string.IsNullOrEmpty(trackName)) return false;
				Reanimation parent = parentEntity as Reanimation;
				if (parent == null)
				{
					Type type = parentEntity.GetType();
					FieldInfo field = null;
					PropertyInfo property = null;
					for (Type t = type; t != null && field == null && property == null; t = t.BaseType)
					{
						field = t.GetField("mBodyReanimID", Flags | BindingFlags.DeclaredOnly);
						if (field == null) property = t.GetProperty("mBodyReanimID", Flags | BindingFlags.DeclaredOnly);
					}
					if (field != null) parent = field.GetValue(parentEntity) as Reanimation;
					else if (property != null) parent = property.GetValue(parentEntity, null) as Reanimation;
				}
				if (parent == null || parent.mDead || parent.mDefinition == null) return false;
				string foundName = null;
				for (int i = 0; i < parent.mDefinition.mTracks.Length; i++)
				{
					if (string.Equals(parent.mDefinition.mTracks[i].mName, trackName, StringComparison.Ordinal)) { foundName = parent.mDefinition.mTracks[i].mName; break; }
				}
				if (foundName == null) return false;
				ReanimatorTrackInstance parentTrack = parent.GetTrackInstanceByName(foundName);
				if (parentTrack == null) return false;
				ModReanimRegistry.Entry entry;
				if (!ModReanimRegistry.TryResolveDefinition(reanimId, out entry)) return false;
				return ModReanimRegistry.CreateInstance(entry, 0f, 0f, parent.mRenderOrder, true, parent, parentTrack, dx, dy) > 0;
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("Reanim", "attach failed: " + ex.Message);
				return false;
			}
		}
	}
}
