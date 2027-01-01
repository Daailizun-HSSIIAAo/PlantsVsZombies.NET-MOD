// ============================================================================
// 模组生态自检（--mod-verify 调用）
//   A-01 清单扩展 / A-02 打包校验与篡改 / A-03 无代码数据 MOD /
//   A-07~A-10 声明式内容与覆盖合并 / A-12 存档指纹 / A-13 apiVersion 策略 /
//   A-04~A-06 管理器服务（导入/更新/启停/排序/档案/失败重试）。
// 全部使用临时目录与独立命名空间，不依赖窗口，不污染真实 Mods/。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using Newtonsoft.Json.Linq;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModEcosystemSelfTest
	{
		// 1x1 透明 PNG（用于 art/resources 校验）
		private static readonly byte[] sPng1x1 = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
		private static readonly string[] sTestModIds = new string[] { "eco_alpha", "eco_beta", "eco_gamma", "eco_text_b", "eco_bad", "eco_fail", "eco_cs_override" };

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> fails = new List<string>();
			Action<string, bool> check = delegate(string name, bool cond)
			{
				if (cond) passed++;
				else { failed++; fails.Add(name); }
			};
			string tempRoot = Path.Combine(Path.GetTempPath(), "pvz_eco_selftest_" + Guid.NewGuid().ToString("N"));
			try
			{
				Directory.CreateDirectory(tempRoot);
				RunManifestAndApiTests(check, tempRoot);
				RunPackageTests(check, tempRoot);
				RunDataContentTests(check, tempRoot);
				RunFingerprintTests(check, tempRoot);
				RunManagerTests(check, tempRoot);
				RunCliTests(check, tempRoot);
			}
			catch (Exception ex)
			{
				failed++;
				fails.Add("exception: " + ex.GetType().Name + ": " + ex.Message + " @ " + ex.StackTrace);
			}
			finally
			{
				try { ModManagerService.BaseDirectoryOverride = null; } catch { }
				try { for (int i = sTestModIds.Length - 1; i >= 0; i--) ModDataContentLoader.UnloadForMod(sTestModIds[i]); } catch { }
				try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
			}
			bool ok = failed == 0;
			theReport.AppendLine("模组生态自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (ok ? "（清单/apiVersion/contentHash / 打包校验与篡改 / 纯数据内容合并·null删除·C#覆盖·回滚·文本语言 / 存档指纹 v7 / 管理器导入·更新·启停·排序·档案·归档恢复·失败重试 / CLI 模板）" : " [" + string.Join("; ", fails.ToArray()) + "]"));
			return ok;
		}

		// ================= A-01 / A-13 清单与 API 版本 =================

		private static void RunManifestAndApiTests(Action<string, bool> check, string root)
		{
			int maj, min; string err, warn;
			check("apiVersion parse 1.2", ModApiVersionPolicy.TryParse("1.2", out maj, out min) && maj == 1 && min == 2);
			check("apiVersion parse rejects 1.2.3", !ModApiVersionPolicy.TryParse("1.2.3", out maj, out min));
			check("apiVersion same host accepted no warning", ModApiVersionPolicy.Check("1.0", out err, out warn) && err == null && warn == null);
			check("apiVersion missing accepted", ModApiVersionPolicy.Check(null, out err, out warn) && err == null);
			check("apiVersion major mismatch rejected with clear message", !ModApiVersionPolicy.Check("2.0", out err, out warn) && err != null && err.Contains("主版本不兼容") && err.Contains("v1.0"));
			check("apiVersion newer minor rejected", !ModApiVersionPolicy.Check("1.5", out err, out warn) && err != null && err.Contains("次版本高于宿主"));
			check("apiVersion malformed rejected", !ModApiVersionPolicy.Check("one", out err, out warn) && err != null && err.Contains("格式非法"));
			check("manifest schema knows new fields", ModManifestSchema.IsKnownField("schemaVersion") && ModManifestSchema.IsKnownField("apiVersion") && ModManifestSchema.IsKnownField("contentHash") && ModManifestSchema.IsKnownField("locale") && ModManifestSchema.IsKnownField("content") && ModManifestSchema.IsKnownField("entry") && !ModManifestSchema.IsKnownField("bogusField"));

			string depthErr;
			JObject shallow = new JObject { ["a"] = new JObject { ["b"] = new JObject { ["c"] = 1 } } };
			check("json depth shallow accepted", ModManifestSchema.CheckJsonDepth(shallow, ModManifestSchema.MaxJsonDepth, out depthErr));
			StringBuilder deep = new StringBuilder("{\"a\":");
			for (int i = 0; i < ModManifestSchema.MaxJsonDepth + 6; i++) deep.Append('[');
			for (int i = 0; i < ModManifestSchema.MaxJsonDepth + 6; i++) deep.Append(']');
			deep.Append('}');
			JObject deepObj;
			check("manifest json depth limit rejects deep nesting", !ModPackageValidator.TryParseManifestJson(deep.ToString(), out deepObj, out err) && err != null && err.Contains("嵌套深度"));

			check("version constraint range", VersionConstraint.Matches("1.2.0", ">=1.0, <2.0", out err));
			check("version constraint mismatch", !VersionConstraint.Matches("1.2.0", ">=2.0", out err));
			check("locale validator accepts zh-CN / en", ModPackageValidator.IsValidLocale("zh-CN") && ModPackageValidator.IsValidLocale("en") && !ModPackageValidator.IsValidLocale("x") && !ModPackageValidator.IsValidLocale("zh CN"));
		}

		// ================= A-02 / A-03 打包与校验 =================

		private static void RunPackageTests(Action<string, bool> check, string root)
		{
			string dir = Path.Combine(root, "pkg_src");
			Directory.CreateDirectory(dir);
			WriteManifest(dir, new JObject
			{
				["id"] = "eco_pkg", ["name"] = "Eco Package", ["version"] = "1.2.3", ["author"] = "selftest",
				["description"] = "纯数据打包自检", ["schemaVersion"] = 1, ["apiVersion"] = "1.0", ["locale"] = "zh-CN", ["content"] = "content.json"
			});
			WriteText(dir, "content.json", ContentPackageModJson("eco_pkg"));
			WriteBytes(dir, "art/images/pkg.png", sPng1x1);
			WriteText(dir, "assets/eco_pkg/note.txt", "note");

			ModPackageReport dirReport = ModPackageValidator.ValidateDirectory(dir, new ModPackageValidationOptions { SkipDependencies = true });
			check("validate directory passes for valid data mod", dirReport.Ok && dirReport.Id == "eco_pkg" && dirReport.Version == "1.2.3" && dirReport.Kind == "data" && dirReport.FileCount >= 3);
			check("validate directory computes sha256 content hash", dirReport.ContentHash.StartsWith("sha256:") && ModContentHasher.IsHashFormat(dirReport.ContentHash));
			check("validate directory is dry-run and has no declared hash", dirReport.DryRun && !dirReport.HasDeclaredHash && !dirReport.ContentHashValid);

			string zipPath = Path.Combine(root, "eco_pkg.zip");
			ModPackageReport packReport = ModPackager.Pack(dir, zipPath);
			check("pack produces zip with matching hash", packReport.Ok && File.Exists(zipPath) && packReport.ContentHash == dirReport.ContentHash && !packReport.DryRun);
			check("packed zip validates and declares matching contentHash", File.Exists(zipPath) && ZipContainsDeclaredHash(zipPath, packReport.ContentHash));
			ModPackageReport zipReport = ModPackageValidator.ValidateZip(zipPath, new ModPackageValidationOptions { SkipDependencies = true });
			check("validate zip passes with declared hash valid", zipReport.Ok && zipReport.Kind == "data" && zipReport.HasDeclaredHash && zipReport.ContentHashValid && zipReport.ContentHash == dirReport.ContentHash);

			// 篡改检测：解压目录改内容后 contentHash 不匹配
			string tamperedDir = Path.Combine(root, "pkg_tampered");
			ZipFile.ExtractToDirectory(zipPath, tamperedDir);
			string extractedContent = Path.Combine(tamperedDir, "content.json");
			File.WriteAllText(extractedContent, File.ReadAllText(extractedContent).Replace("\"damage\": 17", "\"damage\": 99"), new UTF8Encoding(false));
			ModPackageReport tamperedReport = ModPackageValidator.ValidateDirectory(tamperedDir, new ModPackageValidationOptions { SkipDependencies = true });
			check("tampered directory detected by contentHash", !tamperedReport.Ok && tamperedReport.Errors.Any(e => e.Contains("contentHash 不匹配")) && !tamperedReport.ContentHashValid);

			// 篡改检测：直接改 ZIP 内内容条目
			string tamperedZip = Path.Combine(root, "eco_pkg_tampered.zip");
			File.Copy(zipPath, tamperedZip, true);
			using (ZipArchive za = ZipFile.Open(tamperedZip, ZipArchiveMode.Update))
			{
				ZipArchiveEntry ce = za.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == "content.json");
				if (ce != null)
				{
					string text;
					using (StreamReader sr = new StreamReader(ce.Open(), Encoding.UTF8)) text = sr.ReadToEnd();
					ce.Delete();
					ZipArchiveEntry ne = za.CreateEntry("content.json");
					using (StreamWriter sw = new StreamWriter(ne.Open(), new UTF8Encoding(false))) sw.Write(text.Replace("\"damage\": 17", "\"damage\": 99"));
				}
			}
			ModPackageReport tamperedZipReport = ModPackageValidator.ValidateZip(tamperedZip, new ModPackageValidationOptions { SkipDependencies = true });
			check("tampered zip detected by contentHash", !tamperedZipReport.Ok && tamperedZipReport.Errors.Any(e => e.Contains("contentHash 不匹配")));

			// 恶意路径穿越 ZIP
			string evilZip = Path.Combine(root, "evil.zip");
			using (ZipArchive za = ZipFile.Open(evilZip, ZipArchiveMode.Create))
			{
				WriteZipEntry(za, "mod.json", "{\"id\":\"evil_mod\",\"name\":\"Evil\",\"version\":\"1.0.0\"}");
				WriteZipEntry(za, "../escape.txt", "bad");
			}
			ModPackageReport evilReport = ModPackageValidator.ValidateZip(evilZip, new ModPackageValidationOptions { SkipDependencies = true });
			check("zip path traversal rejected", !evilReport.Ok && evilReport.Errors.Any(e => e.Contains("路径非法/穿越")));

			string noManifestZip = Path.Combine(root, "no_manifest.zip");
			using (ZipArchive za = ZipFile.Open(noManifestZip, ZipArchiveMode.Create)) WriteZipEntry(za, "readme.txt", "hi");
			ModPackageReport noManifestReport = ModPackageValidator.ValidateZip(noManifestZip, new ModPackageValidationOptions { SkipDependencies = true });
			check("zip without mod.json rejected", !noManifestReport.Ok && noManifestReport.Errors.Any(e => e.Contains("缺少 mod.json")));

			// 清单字段校验（各错误样例）
			check("manifest schemaVersion future rejected", ManifestError(root, "bad_schema", new JObject { ["id"] = "bad_schema", ["schemaVersion"] = 2 }).Contains("不支持的 schemaVersion"));
			check("manifest apiVersion incompatible rejected", ManifestError(root, "bad_api", new JObject { ["id"] = "bad_api", ["apiVersion"] = "2.0" }).Contains("主版本不兼容"));
			check("manifest locale invalid rejected", ManifestError(root, "bad_locale", new JObject { ["id"] = "bad_locale", ["locale"] = "zh CN" }).Contains("locale 格式非法"));
			check("manifest entry unsafe rejected", ManifestError(root, "bad_entry", new JObject { ["id"] = "bad_entry", ["entry"] = "../evil.dll" }).Contains("安全相对路径"));
			check("manifest content unsafe rejected", ManifestError(root, "bad_content", new JObject { ["id"] = "bad_content", ["content"] = "../x.json" }).Contains("安全相对路径"));
			check("manifest contentHash bad format rejected", ManifestError(root, "bad_hash", new JObject { ["id"] = "bad_hash", ["contentHash"] = "md5:abc" }).Contains("contentHash 必须"));
			check("manifest entry must be dll", ManifestError(root, "bad_ext", new JObject { ["id"] = "bad_ext", ["assembly"] = "mod.exe" }).Contains(".dll"));
			string unknownWarn = ManifestWarnings(root, "unknown_field", new JObject { ["id"] = "unknown_field", ["someNewField"] = 1 });
			check("manifest unknown field is warning only", unknownWarn.Contains("未知清单字段"));

			// 依赖版本约束
			string depDir = Path.Combine(root, "dep_ok");
			WriteManifest(depDir, new JObject { ["id"] = "dep_ok", ["version"] = "1.0.0", ["dependencies"] = new JArray(new JObject { ["mod"] = "base_dep", ["version"] = ">=1.0" }) });
			Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "base_dep", "1.2.0" } };
			ModPackageReport depOk = ModPackageValidator.ValidateDirectory(depDir, new ModPackageValidationOptions { KnownModVersions = known });
			check("dependency constraint satisfied passes", depOk.Ok);
			string depDirBad = Path.Combine(root, "dep_bad");
			WriteManifest(depDirBad, new JObject { ["id"] = "dep_bad", ["version"] = "1.0.0", ["dependencies"] = new JArray(new JObject { ["mod"] = "base_dep", ["version"] = ">=2.0" }) });
			ModPackageReport depBad = ModPackageValidator.ValidateDirectory(depDirBad, new ModPackageValidationOptions { KnownModVersions = known });
			check("dependency constraint violated rejected", !depBad.Ok && depBad.Errors.Any(e => e.Contains("版本不满足")));
			string depDirMissing = Path.Combine(root, "dep_missing");
			WriteManifest(depDirMissing, new JObject { ["id"] = "dep_missing", ["version"] = "1.0.0", ["dependencies"] = new JArray("no_such_mod") });
			ModPackageReport depMissing = ModPackageValidator.ValidateDirectory(depDirMissing, new ModPackageValidationOptions { KnownModVersions = known });
			check("missing dependency rejected", !depMissing.Ok && depMissing.Errors.Any(e => e.Contains("缺少依赖 MOD")));

			// 随包 art 文件缺失：试运行/打包期即失败
			string missArtDir = Path.Combine(root, "miss_art");
			Directory.CreateDirectory(missArtDir);
			WriteManifest(missArtDir, new JObject { ["id"] = "eco_miss", ["version"] = "1.0.0", ["content"] = "content.json" });
			WriteText(missArtDir, "content.json", "{ \"schemaVersion\": 1, \"namespace\": \"eco_miss\", \"art\": [ { \"id\": \"ghost_art\", \"name\": \"Ghost\", \"path\": \"ghost.png\", \"frameCount\": 1 } ] }");
			ModPackageReport missArt = ModPackageValidator.ValidateDirectory(missArtDir, new ModPackageValidationOptions { SkipDependencies = true });
			check("missing art file in package rejected at validate time", !missArt.Ok && missArt.Errors.Any(e => e.Contains("引用的随包文件不存在")));

			// 试运行不产生注册副作用
			string dryJson = "{ \"schemaVersion\": 1, \"namespace\": \"eco_dry\", \"plants\": [ { \"id\": \"dry_plant\", \"name\": \"Dry\", \"visual\": 0, \"cost\": 10, \"maxHealth\": 100 } ] }";
			List<string> dryErrors = ModDataContentLoader.ValidateDocumentJson(dryJson, "eco_dry", new Dictionary<string, byte[]>());
			int drySeed;
			JObject dryDef;
			check("dry-run content validation registers nothing", dryErrors.Count == 0 && !ModContentRegistry.TryGetPlantSeedTypeById("eco_dry:dry_plant", out drySeed) && !ModDataContentLoader.TryGetMergedDefinition("plants", "eco_dry:dry_plant", out dryDef));
		}

		private static string ManifestError(string root, string name, JObject manifest)
		{
			string dir = Path.Combine(root, name);
			WriteManifest(dir, manifest);
			ModPackageReport r = ModPackageValidator.ValidateDirectory(dir, new ModPackageValidationOptions { SkipDependencies = true });
			return r.Ok ? string.Empty : string.Join("; ", r.Errors.ToArray());
		}

		private static string ManifestWarnings(string root, string name, JObject manifest)
		{
			string dir = Path.Combine(root, name);
			WriteManifest(dir, manifest);
			ModPackageReport r = ModPackageValidator.ValidateDirectory(dir, new ModPackageValidationOptions { SkipDependencies = true });
			return string.Join("; ", r.Warnings.ToArray());
		}

		private static bool ZipContainsDeclaredHash(string zipPath, string expectedHash)
		{
			try
			{
				using (ZipArchive za = ZipFile.OpenRead(zipPath))
				{
					ZipArchiveEntry e = za.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/') == "mod.json");
					if (e == null) return false;
					using (StreamReader sr = new StreamReader(e.Open(), Encoding.UTF8))
					{
						JObject m = JObject.Parse(sr.ReadToEnd());
						return string.Equals((string)m["contentHash"], expectedHash, StringComparison.OrdinalIgnoreCase);
					}
				}
			}
			catch { return false; }
		}

		private static string ContentPackageModJson(string id)
		{
			return @"{
  ""schemaVersion"": 1,
  ""namespace"": """ + id + @""",
  ""art"": [ { ""id"": ""pkg_art"", ""name"": ""PkgArt"", ""path"": ""pkg.png"", ""frameWidth"": 1, ""frameHeight"": 1, ""frameCount"": 1 } ],
  ""projectiles"": [ { ""id"": ""pkg_bolt"", ""name"": ""PkgBolt"", ""visual"": 0, ""damage"": 17, ""visualArtId"": ""pkg_art"", ""tint"": [10, 20, 30] } ],
  ""plants"": [ { ""id"": ""pkg_plant"", ""name"": ""PkgPlant"", ""visual"": 0, ""cost"": 75, ""maxHealth"": 300, ""shoots"": { ""projectile"": ""pkg_bolt"", ""every"": 100, ""shots"": 1 } } ],
  ""presentation"": { ""views"": { ""pkg_plant"": { ""scale"": 1.1 } } },
  ""resources"": [ { ""id"": ""pkg_txt"", ""path"": ""assets/eco_pkg/note.txt"", ""type"": ""text"" } ],
  ""text"": { ""zh-CN"": { ""eco_pkg.hello"": ""hi"" } }
}";
		}

		// ================= A-03 / A-07~A-10 声明式内容 =================

		private static void RunDataContentTests(Action<string, bool> check, string root)
		{
			// art/sounds 注册按 Mods 根目录下的 <owner>/art/... 解析文件：把临时内容 MOD 放进该结构并用 override 指向它。
			string contentModsRoot = Path.Combine(root, "content_mods");
			ModResourceGuard.ModsRootOverride = contentModsRoot;
			try
			{
				RunDataContentTestsCore(check, contentModsRoot);
			}
			finally
			{
				ModResourceGuard.ModsRootOverride = null;
			}
		}

		private static void RunDataContentTestsCore(Action<string, bool> check, string contentModsRoot)
		{
			string dirA = Path.Combine(contentModsRoot, "eco_alpha");
			Directory.CreateDirectory(dirA);
			WriteText(dirA, "content.json", @"{
  ""schemaVersion"": 1,
  ""namespace"": ""eco_alpha"",
  ""locale"": ""zh-CN"",
  ""art"": [ { ""id"": ""alpha_art"", ""name"": ""AlphaArt"", ""path"": ""alpha.png"", ""frameWidth"": 1, ""frameHeight"": 1, ""frameCount"": 1 } ],
  ""projectiles"": [ { ""id"": ""alpha_bolt"", ""name"": ""AlphaBolt"", ""visual"": 0, ""damage"": 25, ""tint"": [10, 20, 30] } ],
  ""plants"": [ { ""id"": ""alpha_plant"", ""name"": ""AlphaPlant"", ""visual"": 0, ""cost"": 125, ""maxHealth"": 450, ""refreshTime"": 700, ""shoots"": { ""projectile"": ""alpha_bolt"", ""every"": 120, ""shots"": 1, ""behavior"": ""periodic_fire"" } } ],
  ""zombies"": [ { ""id"": ""alpha_zombie"", ""name"": ""AlphaZombie"", ""base"": 0, ""elitePoints"": 1, ""healthScale"": 1.2, ""speedScale"": 1.0 } ],
  ""seeds"": [ { ""id"": ""alpha_seed"", ""name"": ""AlphaSeed"", ""artId"": ""alpha_art"", ""frameIndex"": 0, ""seedTypes"": [1], ""priority"": 5 } ],
  ""presentation"": { ""views"": { ""alpha_plant"": { ""scale"": 1.25, ""offsetX"": 2, ""offsetY"": -3, ""alpha"": 0.9, ""layer"": 2, ""tint"": [255, 200, 150] } } },
  ""resources"": [ { ""id"": ""alpha_patch"", ""path"": ""assets/eco_alpha/patch.txt"", ""type"": ""text"" } ],
  ""text"": { ""zh-CN"": { ""eco_alpha.greeting"": ""你好Alpha"" } }
}");
			WriteBytes(dirA, "art/images/alpha.png", sPng1x1);
			WriteText(dirA, "assets/eco_alpha/patch.txt", "patch");

			List<string> log = new List<string>();
			Action<string> logFn = delegate(string s) { log.Add(s); };
			ModInfo infoA = new ModInfo { Id = "eco_alpha", Version = "1.0.0", Directory = dirA, ContentFile = "content.json" };
			bool appliedA = ModDataContentLoader.ApplyForMod(infoA, dirA, logFn);
			check("data mod applies without code/assembly", appliedA && ModDataContentLoader.GetContentSourceKind("eco_alpha") == "content.json");

			int alphaSeed; bool alphaFound = ModContentRegistry.TryGetPlantSeedTypeById("eco_alpha:alpha_plant", out alphaSeed);
			ModPlantDefinition alphaPlant = alphaFound ? ModContentRegistry.GetPlantDefinition(alphaSeed) : null;
			int alphaProjType; bool alphaProjFound = ModContentRegistry.TryGetProjectileTypeById("eco_alpha:alpha_bolt", out alphaProjType);
			ModProjectileDefinition alphaProj = alphaProjFound ? ModContentRegistry.GetProjectileDefinition(alphaProjType) : null;
			check("data plant registered with fields", alphaFound && alphaPlant != null && alphaPlant.Cost == 125 && alphaPlant.MaxHealth == 450 && alphaPlant.RefreshTime == 700 && alphaPlant.AlwaysAvailable && alphaPlant.ProjectileType == alphaProjType);
			check("data projectile registered with fields/tint", alphaProjFound && alphaProj != null && alphaProj.Damage == 25 && alphaProj.TintR == 10 && alphaProj.TintG == 20 && alphaProj.TintB == 30);
			int alphaZid; bool alphaZfound = ModContentRegistry.TryGetZombieArchetypeId("eco_alpha:alpha_zombie", out alphaZid);
			ModZombieArchetypeDefinition alphaZ = alphaZfound ? ModContentRegistry.GetZombieArchetype(alphaZid) : null;
			check("data zombie registered with scales", alphaZfound && alphaZ != null && alphaZ.ElitePoints == 1 && Math.Abs(alphaZ.HealthScale - 1.2f) < 0.001f && Math.Abs(alphaZ.SpeedScale - 1.0f) < 0.001f);

			JObject mergedPlant;
			check("merged definition queryable", ModDataContentLoader.TryGetMergedDefinition("plants", "eco_alpha:alpha_plant", out mergedPlant) && (string)mergedPlant["name"] == "AlphaPlant" && (int)mergedPlant["cost"] == 125);
			JObject view;
			check("presentation view override stored", ModDataContentLoader.TryGetPresentationOverride("eco_alpha:alpha_plant", out view) && view != null && Math.Abs((float)view["scale"] - 1.25f) < 0.001f && (int)view["layer"] == 2);
			ModDeclaredResource res;
			check("declared resource registered", ModDataContentLoader.TryGetDeclaredResource("eco_alpha:alpha_patch", out res) && res != null && res.RelativePath == "assets/eco_alpha/patch.txt" && res.Type == "text");
			check("text/locale registered with zh-CN", ModTextRegistry.DefaultLocale == "zh-CN" && ModTextRegistry.GetModLocale("eco_alpha") == "zh-CN" && ModTextRegistry.Resolve("eco_alpha.greeting") == "你好Alpha");

			// ---- 覆盖合并：对象逐字段、null 删除字段、标量整体替换、后加载者胜 ----
			string dirB = Path.Combine(contentModsRoot, "eco_beta");
			Directory.CreateDirectory(dirB);
			WriteText(dirB, "content.json", @"{
  ""schemaVersion"": 1,
  ""namespace"": ""eco_beta"",
  ""plants"": [ { ""id"": ""eco_alpha:alpha_plant"", ""cost"": 75, ""maxHealth"": null } ],
  ""projectiles"": [ { ""id"": ""eco_alpha:alpha_bolt"", ""damage"": 40, ""tint"": null } ]
}");
			ModInfo infoB = new ModInfo { Id = "eco_beta", Version = "1.0.0", Directory = dirB, ContentFile = "content.json" };
			bool appliedB = ModDataContentLoader.ApplyForMod(infoB, dirB, logFn);
			ModDataContentLoader.TryGetMergedDefinition("plants", "eco_alpha:alpha_plant", out mergedPlant);
			JObject mergedProj;
			ModDataContentLoader.TryGetMergedDefinition("projectiles", "eco_alpha:alpha_bolt", out mergedProj);
			ModPlantDefinition alphaAfterB = alphaFound ? ModContentRegistry.GetPlantDefinition(alphaSeed) : null;
			ModProjectileDefinition projAfterB = alphaProjFound ? ModContentRegistry.GetProjectileDefinition(alphaProjType) : null;
			check("override merges fields and keeps identity", appliedB && mergedPlant != null && (string)mergedPlant["name"] == "AlphaPlant" && (int)mergedPlant["cost"] == 75 && mergedPlant["maxHealth"] == null && mergedPlant["shoots"] != null);
			check("override null deletes field (projectile tint removed)", mergedProj != null && mergedProj["tint"] == null && (int)mergedProj["damage"] == 40);
			check("override reaches registered definitions", alphaAfterB != null && alphaAfterB.Cost == 75 && alphaAfterB.MaxHealth == 300 && projAfterB != null && projAfterB.Damage == 40);

			string dirC = Path.Combine(contentModsRoot, "eco_gamma");
			Directory.CreateDirectory(dirC);
			WriteText(dirC, "content.json", "{ \"schemaVersion\": 1, \"namespace\": \"eco_gamma\", \"projectiles\": [ { \"id\": \"eco_alpha:alpha_bolt\", \"damage\": 33 } ] }");
			ModInfo infoC = new ModInfo { Id = "eco_gamma", Version = "1.0.0", Directory = dirC, ContentFile = "content.json" };
			bool appliedC = ModDataContentLoader.ApplyForMod(infoC, dirC, logFn);
			ModProjectileDefinition projAfterC = alphaProjFound ? ModContentRegistry.GetProjectileDefinition(alphaProjType) : null;
			ModPlantDefinition plantAfterC = alphaFound ? ModContentRegistry.GetPlantDefinition(alphaSeed) : null;
			check("last loaded mod wins on same field; earlier overrides intact", appliedC && projAfterC != null && projAfterC.Damage == 33 && plantAfterC != null && plantAfterC.Cost == 75);

			// ---- 文本/语言：最后声明 locale 的启用 MOD 成为默认语言，卸载回退 ----
			string dirT = Path.Combine(contentModsRoot, "eco_text_b");
			Directory.CreateDirectory(dirT);
			WriteText(dirT, "content.json", "{ \"schemaVersion\": 1, \"namespace\": \"eco_text_b\", \"locale\": \"en-US\", \"text\": { \"en-US\": { \"eco_alpha.greeting\": \"Hello Alpha\", \"eco_text_b.extra\": \"Extra\" } } }");
			ModInfo infoT = new ModInfo { Id = "eco_text_b", Version = "1.0.0", Directory = dirT, ContentFile = "content.json" };
			bool appliedT = ModDataContentLoader.ApplyForMod(infoT, dirT, logFn);
			check("later locale mod becomes default locale", appliedT && ModTextRegistry.DefaultLocale == "en-US" && ModTextRegistry.Resolve("eco_alpha.greeting") == "Hello Alpha" && ModTextRegistry.Resolve("eco_alpha.greeting", "zh-CN") == "你好Alpha" && ModTextRegistry.Resolve("eco_text_b.extra") == "Extra");
			ModDataContentLoader.UnloadForMod("eco_text_b");
			check("unload locale mod restores previous default locale", ModTextRegistry.DefaultLocale == "zh-CN" && ModTextRegistry.Resolve("eco_alpha.greeting") == "你好Alpha" && ModTextRegistry.Resolve("eco_text_b.extra") == null);

			// ---- 校验错误样例：字段范围/拼错/引用/命名空间；失败不改变已有定义 ----
			string rRange = ApplyBadResult(contentModsRoot, "eco_bad_range", "{ \"schemaVersion\": 1, \"namespace\": \"eco_bad\", \"plants\": [ { \"id\": \"bad_plant\", \"name\": \"Bad\", \"visual\": 0, \"cost\": 50000 } ] }");
			check("field range error reports table/id/field", rRange.Contains("plants[bad_plant].cost") && rRange.Contains("超出范围"));
			string rField = ApplyBadResult(contentModsRoot, "eco_bad_field", "{ \"schemaVersion\": 1, \"namespace\": \"eco_bad\", \"plants\": [ { \"id\": \"bad_plant\", \"name\": \"Bad\", \"manaa\": 1 } ] }");
			check("unknown field error reports field path", rField.Contains("plants[bad_plant].manaa") && rField.Contains("未知字段"));
			string rRef = ApplyBadResult(contentModsRoot, "eco_bad_ref", "{ \"schemaVersion\": 1, \"namespace\": \"eco_bad\", \"plants\": [ { \"id\": \"bad_plant\", \"name\": \"Bad\", \"shoots\": { \"projectile\": \"missing_shot\", \"every\": 100 } } ] }");
			check("reference error reports missing projectile", rRef.Contains("shoots.projectile") && rRef.Contains("引用不存在/未声明"));
			string rNs = ApplyBadResult(contentModsRoot, "eco_bad_ns", "{ \"schemaVersion\": 1, \"namespace\": \"other_mod\", \"plants\": [ { \"id\": \"bad_plant\" } ] }");
			check("namespace mismatch rejected", rNs.Contains("namespace 必须与 MOD id 一致"));
			string rBeh = ApplyBadResult(contentModsRoot, "eco_bad_beh", "{ \"schemaVersion\": 1, \"namespace\": \"eco_bad\", \"plants\": [ { \"id\": \"bad_plant\", \"shoots\": { \"projectile\": \"eco_alpha:alpha_bolt\", \"every\": 100, \"behavior\": \"magic\" } } ] }");
			check("unsupported behavior whitelist error", rBeh.Contains("behavior") && rBeh.Contains("不支持"));

			// 整 MOD 回滚/部分失败不落地：先合法植物后非法植物
			string dirFail = Path.Combine(contentModsRoot, "eco_fail");
			Directory.CreateDirectory(dirFail);
			WriteText(dirFail, "content.json", "{ \"schemaVersion\": 1, \"namespace\": \"eco_fail\", \"plants\": [ { \"id\": \"ok_plant\", \"name\": \"Ok\", \"visual\": 0, \"cost\": 10 }, { \"id\": \"bad_plant\", \"name\": \"Bad\", \"visual\": 0, \"cost\": -5 } ] }");
			ModInfo infoFail = new ModInfo { Id = "eco_fail", Version = "1.0.0", Directory = dirFail, ContentFile = "content.json" };
			bool appliedFail = ModDataContentLoader.ApplyForMod(infoFail, dirFail, logFn);
			int okSeed; JObject okDef;
			check("failed mod rolls back whole mod (no partial plant)", !appliedFail && !ModContentRegistry.TryGetPlantSeedTypeById("eco_fail:ok_plant", out okSeed) && !ModDataContentLoader.TryGetMergedDefinition("plants", "eco_fail:ok_plant", out okDef));
			ModDataContentLoader.TryGetMergedDefinition("plants", "eco_alpha:alpha_plant", out mergedPlant);
			check("failed mod leaves existing definitions untouched", mergedPlant != null && (int)mergedPlant["cost"] == 75);

			// 覆盖目标不存在
			string rTarget = ApplyBadResult(contentModsRoot, "eco_bad_target", "{ \"schemaVersion\": 1, \"namespace\": \"eco_bad\", \"plants\": [ { \"id\": \"no_such_mod:nothing\", \"cost\": 10 } ] }");
			check("override of missing target rejected", rTarget.Contains("覆盖目标不存在"));

			// ---- C# 注册定义被数据 MOD 覆盖（后加载者胜，未改字段保留，卸载恢复 C# 原值）----
			ModPlantDefinition csDef = new ModPlantDefinition { Id = "cs_plant", Name = "CsPlant", VisualSeedType = 0, Cost = 200, MaxHealth = 400, RefreshTime = 750, AlwaysAvailable = true };
			int csSeed = ModContentRegistry.RegisterPlant(csDef, "eco_csmod");
			string dirCs = Path.Combine(contentModsRoot, "eco_cs_override");
			Directory.CreateDirectory(dirCs);
			WriteText(dirCs, "content.json", "{ \"schemaVersion\": 1, \"namespace\": \"eco_cs_override\", \"plants\": [ { \"id\": \"eco_csmod:cs_plant\", \"cost\": 90 } ] }");
			ModInfo infoCs = new ModInfo { Id = "eco_cs_override", Version = "1.0.0", Directory = dirCs, ContentFile = "content.json" };
			bool appliedCs = ModDataContentLoader.ApplyForMod(infoCs, dirCs, logFn);
			ModPlantDefinition csAfter = ModContentRegistry.GetPlantDefinition(csSeed);
			check("data mod overrides C#-registered plant (merge keeps untouched fields)", appliedCs && csAfter != null && csAfter.Cost == 90 && csAfter.MaxHealth == 400 && csAfter.Name == "CsPlant");
			string rCsBad = ApplyBadResult(contentModsRoot, "eco_bad_csoverride", "{ \"schemaVersion\": 1, \"namespace\": \"eco_bad\", \"plants\": [ { \"id\": \"eco_csmod:cs_plant\", \"shoots\": { \"projectile\": \"x\", \"every\": 100 } } ] }");
			check("data override of C# def rejects unsupported fields", rCsBad.Contains("不支持修改字段"));
			ModDataContentLoader.UnloadForMod("eco_cs_override");
			ModPlantDefinition csRestored = ModContentRegistry.GetPlantDefinition(csSeed);
			check("unload restores C#-registered definition fields", csRestored != null && csRestored.Cost == 200 && csRestored.MaxHealth == 400);
			try { ModContentRegistry.UnregisterPlant("eco_csmod:cs_plant"); } catch { }

			// 反注册清理
			ModDataContentLoader.UnloadForMod("eco_gamma");
			ModDataContentLoader.UnloadForMod("eco_beta");
			ModDataContentLoader.UnloadForMod("eco_alpha");
			ModDataContentLoader.TryGetPresentationOverride("eco_alpha:alpha_plant", out view);
			int afterUnloadSeed; bool plantActiveAfterUnload = ModContentRegistry.TryGetPlantSeedTypeById("eco_alpha:alpha_plant", out afterUnloadSeed) && ModContentRegistry.IsPlantActive(afterUnloadSeed);
			int gammaProj; bool gammaProjActive = ModContentRegistry.TryGetProjectileTypeById("eco_alpha:alpha_bolt", out gammaProj) && ModContentRegistry.IsProjectileActive(gammaProj);
			JObject afterUnloadMerged;
			check("unload removes data definitions/resources/text/views", !plantActiveAfterUnload && !gammaProjActive && !ModDataContentLoader.TryGetMergedDefinition("plants", "eco_alpha:alpha_plant", out afterUnloadMerged) && view == null && ModDataContentLoader.GetContentSourceKind("eco_alpha") == null && ModTextRegistry.Resolve("eco_alpha.greeting") == null && ModTextRegistry.GetModLocale("eco_alpha") == null);
		}

		/// <summary>应用非法 MOD：失败时返回错误日志文本；若意外成功返回 "__APPLIED__"。</summary>
		private static string ApplyBadResult(string root, string name, string contentJson)
		{
			string dir = Path.Combine(root, name);
			Directory.CreateDirectory(dir);
			WriteText(dir, "content.json", contentJson);
			List<string> log = new List<string>();
			ModInfo info = new ModInfo { Id = "eco_bad", Version = "1.0.0", Directory = dir, ContentFile = "content.json" };
			bool ok = ModDataContentLoader.ApplyForMod(info, dir, delegate(string s) { log.Add(s); });
			if (ok) return "__APPLIED__";
			return string.Join("\n", log.ToArray());
		}

		// ================= A-12 存档内容指纹 =================

		private static void RunFingerprintTests(Action<string, bool> check, string root)
		{
			string fpRoot = Path.Combine(root, "fp");
			Directory.CreateDirectory(fpRoot);
			string codeDir = Path.Combine(fpRoot, "code_mod");
			Directory.CreateDirectory(codeDir);
			WriteManifest(codeDir, new JObject { ["id"] = "fp_code", ["name"] = "FPCode", ["version"] = "1.0.0", ["assembly"] = "fp_code.dll" });
			WriteBytes(codeDir, "fp_code.dll", new byte[] { 1, 2, 3, 4 });

			string dataDir = Path.Combine(fpRoot, "data_mod");
			Directory.CreateDirectory(dataDir);
			WriteManifest(dataDir, new JObject { ["id"] = "fp_data", ["name"] = "FPData", ["version"] = "2.0.0", ["content"] = "content.json" });
			string dataContentPath = Path.Combine(dataDir, "content.json");
			File.WriteAllText(dataContentPath, "{ \"schemaVersion\": 1, \"namespace\": \"fp_data\", \"plants\": [ { \"id\": \"p\", \"name\": \"P\", \"cost\": 10, \"maxHealth\": 100 } ] }", new UTF8Encoding(false));

			string presDir = Path.Combine(fpRoot, "pres_mod");
			Directory.CreateDirectory(presDir);
			WriteManifest(presDir, new JObject { ["id"] = "fp_pres", ["name"] = "FPPres", ["version"] = "1.0.0", ["content"] = "content.json" });
			string presContentPath = Path.Combine(presDir, "content.json");
			File.WriteAllText(presContentPath, "{ \"schemaVersion\": 1, \"namespace\": \"fp_pres\", \"presentation\": { \"views\": { \"x\": { \"scale\": 1.1 } } }, \"resources\": [], \"text\": { \"zh-CN\": { \"fp_pres.title\": \"T\" } } }", new UTF8Encoding(false));

			string resDir = Path.Combine(fpRoot, "res_mod");
			Directory.CreateDirectory(Path.Combine(resDir, "assets", "fp_res"));
			WriteManifest(resDir, new JObject { ["id"] = "fp_res", ["name"] = "FPRes", ["version"] = "1.0.0" });
			WriteText(resDir, "assets/fp_res/note.txt", "res");

			ModInfo code = new ModInfo { Id = "fp_code", Version = "1.0.0", Directory = codeDir, Assembly = "fp_code.dll" };
			ModInfo data = new ModInfo { Id = "fp_data", Version = "2.0.0", Directory = dataDir, ContentFile = "content.json" };
			ModInfo pres = new ModInfo { Id = "fp_pres", Version = "1.0.0", Directory = presDir, ContentFile = "content.json" };
			ModInfo res = new ModInfo { Id = "fp_res", Version = "1.0.0", Directory = resDir };
			check("fingerprint relevance: code/data true, presentation/resource false", ModSaveContentFingerprint.IsGameplayRelevant(code) && ModSaveContentFingerprint.IsGameplayRelevant(data) && !ModSaveContentFingerprint.IsGameplayRelevant(pres) && !ModSaveContentFingerprint.IsGameplayRelevant(res) && !ModSaveContentFingerprint.IsGameplayRelevant(null));
			check("content gameplay detection", ModSaveContentFingerprint.ContentHasGameplay(dataContentPath) && !ModSaveContentFingerprint.ContentHasGameplay(presContentPath));

			string digest1 = ModSaveContentFingerprint.ComputeModDigest(data);
			string digest2 = ModSaveContentFingerprint.ComputeModDigest(data);
			check("mod digest stable and well formed", digest1.StartsWith("sha256:") && digest1 == digest2);
			ModInfo dataWithDeclared = new ModInfo { Id = "fp_data", Version = "2.0.0", Directory = dataDir, ContentFile = "content.json", ContentHash = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef" };
			check("declared contentHash preferred as digest", ModSaveContentFingerprint.ComputeModDigest(dataWithDeclared) == dataWithDeclared.ContentHash);
			File.WriteAllText(dataContentPath, File.ReadAllText(dataContentPath).Replace("\"cost\": 10", "\"cost\": 20"), new UTF8Encoding(false));
			string digest3 = ModSaveContentFingerprint.ComputeModDigest(data);
			check("digest changes when content changes", digest3 != digest1);

			ModContentFingerprint cur = ModSaveContentFingerprint.ComputeCurrent();
			ModContentFingerprint cur2 = ModSaveContentFingerprint.ComputeCurrent();
			check("current fingerprint computed with stable hash", cur != null && cur.Hash.StartsWith("sha256:") && cur.Hash == cur2.Hash && cur.Protocol == ModSaveContentFingerprint.ProtocolVersion && cur.BaseContentVersion == ModSaveContentFingerprint.BaseContentVersion);

			ModContentFingerprint saved = new ModContentFingerprint();
			saved.GameVersion = "test-game";
			saved.Hash = "sha256:aaaa";
			saved.Entries.Add(new ModFingerprintEntry { Id = "mod_a", Version = "1.0.0", Digest = "sha256:111", Kind = "code" });
			saved.Entries.Add(new ModFingerprintEntry { Id = "mod_b", Version = "1.0.0", Digest = "sha256:222", Kind = "data" });
			ModContentFingerprint same = new ModContentFingerprint();
			same.GameVersion = "test-game"; same.Hash = "sha256:aaaa";
			same.Entries.Add(new ModFingerprintEntry { Id = "mod_a", Version = "1.0.0", Digest = "sha256:111", Kind = "code" });
			same.Entries.Add(new ModFingerprintEntry { Id = "mod_b", Version = "1.0.0", Digest = "sha256:222", Kind = "data" });
			string detail;
			check("identical fingerprint compares equal", ModSaveContentFingerprint.Compare(saved, same, out detail) && detail == null);

			ModContentFingerprint changed = new ModContentFingerprint();
			changed.GameVersion = "test-game"; changed.Hash = "sha256:bbbb";
			changed.Entries.Add(new ModFingerprintEntry { Id = "mod_a", Version = "1.1.0", Digest = "sha256:333", Kind = "code" });
			changed.Entries.Add(new ModFingerprintEntry { Id = "mod_c", Version = "1.0.0", Digest = "sha256:444", Kind = "data" });
			bool cmpChanged = ModSaveContentFingerprint.Compare(saved, changed, out detail);
			check("changed fingerprint reports add/remove/change detail", !cmpChanged && detail != null && detail.Contains("新增玩法 MOD: mod_c") && detail.Contains("移除玩法 MOD: mod_b") && detail.Contains("玩法 MOD 变更: mod_a"));

			ModContentFingerprint reordered = new ModContentFingerprint();
			reordered.GameVersion = "test-game"; reordered.Hash = "sha256:cccc";
			reordered.Entries.Add(saved.Entries[1]);
			reordered.Entries.Add(saved.Entries[0]);
			bool cmpReordered = ModSaveContentFingerprint.Compare(saved, reordered, out detail);
			check("reordered fingerprint reports load order change", !cmpReordered && detail != null && detail.Contains("加载顺序变化"));

			ModContentFingerprint protoOld = new ModContentFingerprint();
			protoOld.Protocol = "pvz-save/0"; protoOld.GameVersion = "test-game"; protoOld.Hash = "sha256:aaaa";
			protoOld.Entries.Add(saved.Entries[0]); protoOld.Entries.Add(saved.Entries[1]);
			bool cmpProto = ModSaveContentFingerprint.Compare(saved, protoOld, out detail);
			check("protocol mismatch rejected even with same hash", !cmpProto && detail != null && detail.Contains("存档协议"));

			string serialized = ModSaveContentFingerprint.Serialize(saved);
			ModContentFingerprint restored = ModSaveContentFingerprint.Deserialize(serialized);
			check("fingerprint serialize/deserialize roundtrip", restored != null && restored.Hash == saved.Hash && restored.Protocol == saved.Protocol && restored.Entries.Count == 2 && restored.Entries[1].Id == "mod_b" && restored.Entries[1].Kind == "data" && restored.Entries[1].Digest == "sha256:222");
			check("fingerprint deserialize corrupt returns null", ModSaveContentFingerprint.Deserialize("{not json") == null && ModSaveContentFingerprint.Deserialize("") == null);

			// 读档校验
			List<string> vlog = new List<string>();
			check("validate loaded: legacy save without fingerprint accepted", ModSaveContentFingerprint.ValidateLoaded(null, delegate(string s) { vlog.Add(s); }) && vlog.Any(s => s.Contains("旧存档")));
			check("validate loaded: matching current fingerprint accepted", ModSaveContentFingerprint.ValidateLoaded(cur, null));
			ModContentFingerprint round = ModSaveContentFingerprint.Deserialize(ModSaveContentFingerprint.Serialize(cur));
			check("validate loaded: serialized current fingerprint accepted", ModSaveContentFingerprint.ValidateLoaded(round, null));
			ModSaveContentFingerprint.ClearLastFailureDetail();
			ModContentFingerprint mismatched = new ModContentFingerprint();
			mismatched.Protocol = ModSaveContentFingerprint.ProtocolVersion;
			mismatched.GameVersion = cur.GameVersion;
			mismatched.BaseContentVersion = ModSaveContentFingerprint.BaseContentVersion;
			mismatched.Hash = "sha256:deadbeef";
			mismatched.Entries.Add(new ModFingerprintEntry { Id = "ghost_mod", Version = "0.0.1", Digest = "sha256:ffff", Kind = "code" });
			bool mismatchOk = !ModSaveContentFingerprint.ValidateLoaded(mismatched, null);
			string failDetail = ModSaveContentFingerprint.ConsumeLastFailureDetail();
			check("validate loaded: mismatched fingerprint rejected with detail", mismatchOk && failDetail != null && failDetail.Contains("移除玩法 MOD: ghost_mod") && ModSaveContentFingerprint.ConsumeLastFailureDetail() == null);

			// 存档段 v7 指纹块写入/读取
			Board board = NewBoard();
			Sexy.Buffer buf = new Sexy.Buffer();
			buf.WriteLong(0x309);
			bool wrote = ModSavePersistence.WriteSection(buf, board);
			byte[] raw = new byte[buf.mData.Length];
			Array.Copy(buf.mData.GetBuffer(), raw, raw.Length);
			int version = raw.Length >= 16 ? BitConverter.ToInt32(raw, 8) : 0;
			buf.SeekFront();
			int head = buf.ReadLong();
			ModSaveLoadedData loaded = ModSavePersistence.ReadSection(buf);
			check("save section v7 includes content fingerprint", wrote && version == ModSavePersistence.SectionVersion && version == 7 && head == 0x309 && loaded.HadSection);
			check("save section fingerprint roundtrip equals current", loaded.SavedFingerprint != null && loaded.SavedFingerprint.Hash == cur.Hash && loaded.SavedFingerprint.Protocol == ModSaveContentFingerprint.ProtocolVersion && loaded.SavedFingerprint.BaseContentVersion == ModSaveContentFingerprint.BaseContentVersion);
		}

		private static Board NewBoard()
		{
			Board b = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			b.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			b.mPlants = new List<Plant>(); b.mZombies = new List<Zombie>(); b.mProjectiles = new List<Projectile>();
			b.mCoins = new List<Coin>(); b.mLawnMowers = new List<LawnMower>(); b.mGridItems = new List<GridItem>();
			b.mModGridItems = new List<ModGridItem>(); b.mModCoins = new List<ModCoin>();
			b.mModGridCellAttributes = new Dictionary<int, int[,]>(); b.mModGridRowAttributes = new Dictionary<int, int[]>();
			b.mApp = (LawnApp)FormatterServices.GetUninitializedObject(typeof(LawnApp));
			b.mGridSquareType = new GridSquareType[Constants.MOD_MAX_GRIDSIZEX, Constants.MOD_MAX_GRIDSIZEY];
			b.mPlantRow = new PlantRowType[Constants.MOD_MAX_GRIDSIZEY];
			return b;
		}

		// ================= A-04 / A-05 / A-06 管理器服务 =================

		private static void RunManagerTests(Action<string, bool> check, string root)
		{
			string mgrBase = Path.Combine(root, "mgr_base");
			string modsDir = Path.Combine(mgrBase, "Mods");
			Directory.CreateDirectory(Path.Combine(modsDir, "eco_mgr_seed"));
			WriteManifest(Path.Combine(modsDir, "eco_mgr_seed"), new JObject { ["id"] = "eco_mgr_seed", ["name"] = "Seed", ["version"] = "1.0.0", ["author"] = "t", ["description"] = "seed mod" });

			ModManagerSnapshot first = ModManagerService.Scan(mgrBase);
			check("manager migrates existing disk mods into default profile", first.ActiveProfile == "default" && first.Profiles.Contains("default") && first.Entries.Any(e => e.Id == "eco_mgr_seed" && e.Enabled) && File.Exists(Path.Combine(ModManagerService.GetManagerDirectory(mgrBase), "mod_profiles.json")));

			// 打包三个纯数据 MOD
			string zipA = PackTinyDataMod(root, mgrBase, "eco_mgr_a", "1.0.0", 50);
			string zipA2 = PackTinyDataMod(root, mgrBase, "eco_mgr_a", "1.1.0", 80, "eco_mgr_a_v2");
			string zipB = PackTinyDataMod(root, mgrBase, "eco_mgr_b", "1.0.0", 60);
			string zipC = PackTinyDataMod(root, mgrBase, "eco_mgr_c", "1.0.0", 70);

			// 失败保留 pending，修复后可重试
			string incoming = Path.Combine(mgrBase, "incoming");
			Directory.CreateDirectory(incoming);
			string missingZip = Path.Combine(incoming, "eco_mgr_a.zip");
			ModManagerService.QueueImport(missingZip, false, mgrBase);
			ModManagerApplyReport failedImport = ModManagerService.ApplyPending(mgrBase);
			ModManagerSnapshot afterFail = ModManagerService.Scan(mgrBase);
			check("failed import stays pending with last error", !failedImport.Ok && failedImport.Failed.Count == 1 && failedImport.Failed[0].Contains("ZIP 文件不存在") && afterFail.Pending.Count == 1 && afterFail.Pending[0].LastError.Contains("ZIP 文件不存在"));
			File.Copy(zipA, missingZip, true);
			ModManagerApplyReport retry = ModManagerService.ApplyPending(mgrBase);
			ModManagerSnapshot afterRetry = ModManagerService.Scan(mgrBase);
			check("retry after fixing zip succeeds and clears pending", retry.Ok && retry.Applied.Count == 1 && afterRetry.Pending.Count == 0 && afterRetry.Entries.Any(e => e.Id == "eco_mgr_a" && e.Enabled && e.Kind == "data" && e.InstalledOnDisk && e.Error == string.Empty));
			string archA = Path.Combine(ModManagerService.GetArchivesDirectory(mgrBase), "eco_mgr_a");
			bool archAExists = Directory.Exists(archA);
			int archACount = archAExists ? Directory.GetFiles(archA, "*.zip").Length : 0;
			check("imported zip extracted to Mods and archived by id+hash [archExists=" + archAExists + " count=" + archACount + "]", File.Exists(Path.Combine(modsDir, "eco_mgr_a", "content.json")) && File.Exists(Path.Combine(modsDir, "eco_mgr_a", "mod.json")) && archACount >= 1);

			// 同 ID 不更新 -> 失败；带更新 -> 成功
			ModManagerService.QueueImport(zipA, false, mgrBase);
			ModManagerApplyReport dup = ModManagerService.ApplyPending(mgrBase);
			check("duplicate import without update rejected", !dup.Ok && dup.Failed[0].Contains("MOD 已安装"));
			File.Delete(Path.Combine(ModManagerService.GetManagerDirectory(mgrBase), "pending.json"));
			ModManagerService.QueueImport(zipA2, true, mgrBase);
			ModManagerApplyReport upd = ModManagerService.ApplyPending(mgrBase);
			ModManagerSnapshot afterUpd = ModManagerService.Scan(mgrBase);
			ModManagerEntry entryA = afterUpd.Entries.FirstOrDefault(e => e.Id == "eco_mgr_a");
			check("same-id import with update replaces installed files", upd.Ok && entryA != null && entryA.Version == "1.1.0" && File.ReadAllText(Path.Combine(modsDir, "eco_mgr_a", "content.json")).Contains("\"cost\": 80"));
			check("shared archive keyed by stable content hash after update [archExists=" + Directory.Exists(archA) + " count=" + (Directory.Exists(archA) ? Directory.GetFiles(archA, "*.zip").Length : 0) + "]", Directory.Exists(archA) && Directory.GetFiles(archA, "*.zip").Length >= 1);

			// 启用/禁用
			ModManagerService.QueueEnable("eco_mgr_a", false, mgrBase);
			ModManagerApplyReport dis = ModManagerService.ApplyPending(mgrBase);
			ModManagerEntry entryADisabled = ModManagerService.Scan(mgrBase).Entries.FirstOrDefault(e => e.Id == "eco_mgr_a");
			JObject installedManifest = JObject.Parse(File.ReadAllText(Path.Combine(modsDir, "eco_mgr_a", "mod.json")));
			check("disable writes enabled=false and keeps contentHash valid", dis.Ok && entryADisabled != null && !entryADisabled.Enabled && installedManifest["enabled"] != null && !(bool)installedManifest["enabled"] && ModPackageValidator.ValidateDirectory(Path.Combine(modsDir, "eco_mgr_a"), new ModPackageValidationOptions { SkipDependencies = true, CheckDeclaredHash = true }).Ok);
			ModManagerService.QueueEnable("eco_mgr_a", true, mgrBase);
			ModManagerApplyReport en = ModManagerService.ApplyPending(mgrBase);
			check("enable writes enabled=true", en.Ok && ModManagerService.Scan(mgrBase).Entries.FirstOrDefault(e => e.Id == "eco_mgr_a").Enabled);

			// 导入 B 并上移（B 从 A 之后移到 A 之前）
			ModManagerService.QueueImport(zipB, false, mgrBase);
			ModManagerService.ApplyPending(mgrBase);
			ModManagerService.QueueMove("eco_mgr_b", -1, mgrBase);
			ModManagerApplyReport mv = ModManagerService.ApplyPending(mgrBase);
			ModManagerSnapshot afterMove = ModManagerService.Scan(mgrBase);
			int orderSeed = afterMove.Entries.First(e => e.Id == "eco_mgr_seed").Order;
			int orderB = afterMove.Entries.First(e => e.Id == "eco_mgr_b").Order;
			int orderA = afterMove.Entries.First(e => e.Id == "eco_mgr_a").Order;
			check("move-up swaps order and writes mod.json order", mv.Ok && orderSeed < orderB && orderB < orderA && (int)JObject.Parse(File.ReadAllText(Path.Combine(modsDir, "eco_mgr_b", "mod.json")))["order"] == orderB && (int)JObject.Parse(File.ReadAllText(Path.Combine(modsDir, "eco_mgr_a", "mod.json")))["order"] == orderA);
			ModManagerService.QueueMove("eco_mgr_seed", -1, mgrBase);
			ModManagerApplyReport mvTop = ModManagerService.ApplyPending(mgrBase);
			check("move-up at top is harmless", mvTop.Ok && ModManagerService.Scan(mgrBase).Entries.First(e => e.Id == "eco_mgr_seed").Order == orderSeed);

			// 档案
			string err;
			check("create profile clones active", ModManagerService.CreateProfile("alt", true, mgrBase, out err) && ModManagerService.Scan(mgrBase).Profiles.Contains("alt"));
			check("duplicate/invalid profile rejected", !ModManagerService.CreateProfile("alt", true, mgrBase, out err) && err != null && err.Contains("已存在") && !ModManagerService.CreateProfile("bad/name", true, mgrBase, out err) && err != null && err.Contains("非法"));

			ModManagerService.QueueProfileSwitch("alt", mgrBase);
			ModManagerApplyReport swAlt = ModManagerService.ApplyPending(mgrBase);
			check("switch profile sets active", swAlt.Ok && ModManagerService.Scan(mgrBase).ActiveProfile == "alt");

			// alt 档案：卸载 A（从磁盘删除）
			ModManagerService.QueueUninstall("eco_mgr_a", mgrBase);
			ModManagerApplyReport uninst = ModManagerService.ApplyPending(mgrBase);
			ModManagerSnapshot afterUninst = ModManagerService.Scan(mgrBase);
			check("uninstall removes from active profile and disk", uninst.Ok && !Directory.Exists(Path.Combine(modsDir, "eco_mgr_a")) && !afterUninst.Entries.Any(e => e.Id == "eco_mgr_a"));

			// alt 档案额外导入 C（default 不包含 C）
			ModManagerService.QueueImport(zipC, false, mgrBase);
			ModManagerApplyReport impC = ModManagerService.ApplyPending(mgrBase);
			check("alt profile can hold different mod set", impC.Ok && ModManagerService.Scan(mgrBase).Entries.Any(e => e.Id == "eco_mgr_c"));
			string cArchiveDir = Path.Combine(ModManagerService.GetArchivesDirectory(mgrBase), "eco_mgr_c");
			check("c archive exists before prune", Directory.Exists(cArchiveDir) && Directory.GetFiles(cArchiveDir, "*.zip").Length >= 1);

			// 切回 default：从归档恢复 A，C 被停用
			ModManagerService.QueueProfileSwitch("default", mgrBase);
			ModManagerApplyReport swDef = ModManagerService.ApplyPending(mgrBase);
			ModManagerSnapshot afterDef = ModManagerService.Scan(mgrBase);
			ModManagerEntry restoredA = afterDef.Entries.FirstOrDefault(e => e.Id == "eco_mgr_a");
			ModManagerEntry disabledC = afterDef.Entries.FirstOrDefault(e => e.Id == "eco_mgr_c");
			check("switching back restores missing mod from shared archive", swDef.Ok && restoredA != null && restoredA.InstalledOnDisk && File.Exists(Path.Combine(modsDir, "eco_mgr_a", "content.json")) && File.ReadAllText(Path.Combine(modsDir, "eco_mgr_a", "content.json")).Contains("\"cost\": 80"));
			check("mods outside target profile are disabled on disk", disabledC != null && !disabledC.Enabled && afterDef.ActiveProfile == "default");

			// 删除档案并清理无引用归档
			check("delete profile removes it", ModManagerService.DeleteProfile("alt", mgrBase, out err) && !ModManagerService.Scan(mgrBase).Profiles.Contains("alt"));
			check("deleting profile prunes unreferenced archives", !Directory.Exists(cArchiveDir) || Directory.GetFiles(cArchiveDir, "*.zip").Length == 0);
			check("cannot delete last profile", !ModManagerService.DeleteProfile("default", mgrBase, out err) && err != null);

			// 损坏清单不阻塞其它条目
			string badDir = Path.Combine(modsDir, "eco_mgr_bad");
			Directory.CreateDirectory(badDir);
			WriteText(badDir, "mod.json", "{ not valid json");
			ModManagerSnapshot badSnap = ModManagerService.Scan(mgrBase);
			ModManagerEntry badEntry = badSnap.Entries.FirstOrDefault(e => e.Directory == "eco_mgr_bad");
			check("broken manifest shows error and other mods remain", badEntry != null && badEntry.Error.Contains("mod.json 解析失败") && badSnap.Entries.Any(e => e.Id == "eco_mgr_seed") && badSnap.Entries.Any(e => e.Id == "eco_mgr_a"));

			// 管理器 CLI list
			ModManagerService.BaseDirectoryOverride = mgrBase;
			StringWriter sw = new StringWriter();
			try
			{
				int? code = ModPackageCli.TryRun(new[] { "--mod-manager", "list" }, sw);
				string text = sw.ToString();
				check("manager cli list runs against base override", code == 0 && text.Contains("当前档案: default") && text.Contains("eco_mgr_seed") && text.Contains("eco_mgr_a"));
			}
			finally { ModManagerService.BaseDirectoryOverride = null; }
		}

		private static string PackTinyDataMod(string root, string mgrBase, string id, string version, int cost, string suffix = null)
		{
			string src = Path.Combine(root, "src_" + id + "_" + (suffix ?? version));
			Directory.CreateDirectory(src);
			WriteManifest(src, new JObject { ["id"] = id, ["name"] = id, ["version"] = version, ["author"] = "t", ["description"] = "tiny data mod", ["schemaVersion"] = 1, ["apiVersion"] = "1.0", ["content"] = "content.json" });
			WriteText(src, "content.json", "{ \"schemaVersion\": 1, \"namespace\": \"" + id + "\", \"plants\": [ { \"id\": \"tiny_plant\", \"name\": \"Tiny\", \"visual\": 0, \"cost\": " + cost + ", \"maxHealth\": 200 } ] }");
			string zip = Path.Combine(root, "pkg_" + (suffix ?? id + "_" + version) + ".zip");
			ModPackageReport pack = ModPackager.Pack(src, zip);
			if (!pack.Ok) throw new InvalidOperationException("pack failed for " + id + ": " + pack.Summary);
			return zip;
		}

		// ================= A-11 开发工具模板与 CLI =================

		private static void RunCliTests(Action<string, bool> check, string root)
		{
			string dataDir = Path.Combine(root, "tpl_data");
			StringWriter sw = new StringWriter();
			int? codeData = ModPackageCli.TryRun(new[] { "--mod-init", "data", dataDir, "eco_tpl", "模板示例" }, sw);
			ModPackageReport tplReport = ModPackageValidator.ValidateDirectory(dataDir, new ModPackageValidationOptions { SkipDependencies = true });
			check("cli mod-init data template validates as data mod", codeData == 0 && tplReport.Ok && tplReport.Kind == "data" && File.Exists(Path.Combine(dataDir, "content.json")));

			string resourceDir = Path.Combine(root, "tpl_resource");
			sw = new StringWriter();
			int? codeRes = ModPackageCli.TryRun(new[] { "--mod-init", "resource", resourceDir, "eco_res", "资源模板" }, sw);
			ModPackageReport resReport = ModPackageValidator.ValidateDirectory(resourceDir, new ModPackageValidationOptions { SkipDependencies = true });
			check("cli mod-init resource template validates as resource mod", codeRes == 0 && resReport.Ok && resReport.Kind == "resource" && Directory.Exists(Path.Combine(resourceDir, "assets", "eco_res")));

			string codeDir = Path.Combine(root, "tpl_code");
			sw = new StringWriter();
			int? codeCode = ModPackageCli.TryRun(new[] { "--mod-init", "code", codeDir, "eco_cs", "代码模板" }, sw);
			JObject codeManifest = File.Exists(Path.Combine(codeDir, "mod.json")) ? JObject.Parse(File.ReadAllText(Path.Combine(codeDir, "mod.json"))) : null;
			check("cli mod-init code template emits manifest and source", codeCode == 0 && codeManifest != null && (string)codeManifest["assembly"] == "eco_cs.dll" && File.Exists(Path.Combine(codeDir, "eco_cs.cs")));

			sw = new StringWriter();
			int? codeBad = ModPackageCli.TryRun(new[] { "--mod-init", "bogus", Path.Combine(root, "tpl_bad") }, sw);
			check("cli mod-init rejects unknown template kind", codeBad == 2);

			string zip = Path.Combine(root, "tpl_data.zip");
			sw = new StringWriter();
			int? codePack = ModPackageCli.TryRun(new[] { "--mod-pack", dataDir, zip }, sw);
			check("cli mod-pack packs template", codePack == 0 && File.Exists(zip));
			sw = new StringWriter();
			int? codeValidate = ModPackageCli.TryRun(new[] { "--mod-validate", zip, "--no-deps" }, sw);
			string validateOut = sw.ToString();
			check("cli mod-validate reports pass on packed template", codeValidate == 0 && validateOut.Contains("PASS") && validateOut.Contains("id=eco_tpl"));
			sw = new StringWriter();
			string badZip = Path.Combine(root, "tpl_missing.zip");
			int? codeValidateBad = ModPackageCli.TryRun(new[] { "--mod-validate", badZip }, sw);
			check("cli mod-validate reports failure on missing target", codeValidateBad == 2 && sw.ToString().Contains("FAIL"));
		}

		// ================= 文件辅助 =================

		private static void WriteManifest(string dir, JObject manifest)
		{
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, "mod.json"), manifest.ToString(Newtonsoft.Json.Formatting.Indented).Replace("\r\n", "\n"), new UTF8Encoding(false));
		}

		private static void WriteText(string dir, string rel, string text)
		{
			string full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(full));
			File.WriteAllText(full, text, new UTF8Encoding(false));
		}

		private static void WriteBytes(string dir, string rel, byte[] bytes)
		{
			string full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(full));
			File.WriteAllBytes(full, bytes);
		}

		private static void WriteZipEntry(ZipArchive za, string name, string text)
		{
			ZipArchiveEntry e = za.CreateEntry(name);
			using (StreamWriter w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(text);
		}
	}
}
