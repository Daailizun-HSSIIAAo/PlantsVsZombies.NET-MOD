using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModArtAudioSelfTest
	{
		private const string Owner = "artfx_selftest";
		private const string OtherOwner = "artfx_other";
		private static int sCheckNumber;
		private static readonly StringBuilder sFailedChecks = new StringBuilder();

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

		private static void WriteDummyPng(string full, int width, int height)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(full));
			byte[] header = new byte[24];
			byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
			Buffer.BlockCopy(signature, 0, header, 0, 8);
			header[11] = 13; // IHDR payload length = 13
			header[12] = (byte)'I'; header[13] = (byte)'H'; header[14] = (byte)'D'; header[15] = (byte)'R';
			header[16] = (byte)(width >> 24); header[17] = (byte)(width >> 16); header[18] = (byte)(width >> 8); header[19] = (byte)width;
			header[20] = (byte)(height >> 24); header[21] = (byte)(height >> 16); header[22] = (byte)(height >> 8); header[23] = (byte)height;
			File.WriteAllBytes(full, header);
		}

		private static void PrepareFixtures()
		{
			// These are header-only PNG fixtures for registration tests; no GraphicsDevice is required.
			string images = Path.Combine(ModResourceGuard.ModsRoot, Owner, "art", "images", "fx");
			WriteDummyPng(Path.Combine(images, "bg.png"), 32, 32);
			WriteDummyPng(Path.Combine(images, "new.png"), 8, 8);
			WriteDummyPng(Path.Combine(images, "owned.png"), 8, 8);
			WriteDummyPng(Path.Combine(images, "large.png"), 4096, 1);
			string sounds = Path.Combine(ModResourceGuard.ModsRoot, Owner, "art", "sounds", "fx");
			Directory.CreateDirectory(sounds);
			File.WriteAllBytes(Path.Combine(sounds, "zap.wav"), new byte[] { 0x52, 0x49, 0x46, 0x46 });
			File.WriteAllBytes(Path.Combine(sounds, "a.wav"), new byte[] { 0x52, 0x49, 0x46, 0x46 });
			File.WriteAllBytes(Path.Combine(sounds, "new.wav"), new byte[] { 0x52, 0x49, 0x46, 0x46 });
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string error = null;
			sCheckNumber = 0;
			sFailedChecks.Length = 0;
			try
			{
				PrepareFixtures();
				Cleanup();
				using (ModContext.Activate(new ModOwner(Owner, "ArtFxSelfTest", typeof(ModArtAudioSelfTest).Assembly)))
				{
					// ---- owned art: normalization, scoping, replacement, unregister, cleanup ----
					ModArtDefinition art = ModArtRegistry.RegisterArt(new ModArtDefinition
					{
						Id = "bg", Name = "背景", Path = "fx\\bg.png", FrameWidth = 16, FrameHeight = 16, FrameCount = 4
					});
					Expect(art.IsActive && art.OwnerId == Owner && art.Id == "bg" && art.NamespacedId == Owner + ":bg" && art.Path == "fx/bg.png",
						ref passed, ref failed);
					Expect(ReferenceEquals(ModArtRegistry.GetArtById("bg"), art) && ReferenceEquals(ModArtRegistry.GetArtById(Owner + ":bg"), art),
						ref passed, ref failed);
					using (ModContext.Activate(new ModOwner(OtherOwner, "ArtFxOther", typeof(ModArtAudioSelfTest).Assembly)))
					{
						Expect(ModArtRegistry.GetArtById("bg") == null, ref passed, ref failed);
					}
					Expect(ModArtRegistry.GetArtById(Owner + ":bg") == art, ref passed, ref failed);
					Expect(Rejects(delegate { ModArtRegistry.RegisterArt(null); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "../escape.png" }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/bg.png", FrameWidth = 16 }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/bg.png", FrameCount = 0 }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/missing.png" }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/bg.gif" }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/large.png" }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/bg.png", FrameWidth = 24, FrameHeight = 16 }); })
						&& Rejects(delegate { ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bad", Path = "fx/bg.png", FrameWidth = 16, FrameHeight = 16, FrameCount = 5 }); }),
						ref passed, ref failed);

					ModArtDefinition oldArt = art;
					ModArtDefinition newArt = ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "bg", Path = "fx/new.png" });
					Expect(!oldArt.IsActive && newArt.IsActive && ReferenceEquals(ModArtRegistry.GetArtById("bg"), newArt)
						&& ModArtRegistry.UnregisterArt("bg") && !ModArtRegistry.UnregisterArt("bg") && ModArtRegistry.GetArtById("bg") == null,
						ref passed, ref failed);
					ModArtRegistry.RegisterArt(new ModArtDefinition { Id = "owned", Path = "fx/owned.png" });
					ModArtRegistry.RemoveArtsByOwner(Owner);
					Expect(ModArtRegistry.GetArtById(Owner + ":owned") == null && ModArtRegistry.GetArtIdsByOwner(Owner).Length == 0,
						ref passed, ref failed);

					// ---- native particle recipes: validation, scoping, replacement, cleanup, safe unavailable gate ----
					Func<ModParticleDefinition> makeRecipe = delegate
					{
						return new ModParticleDefinition
						{
							Id = "spark", Name = "火花",
							Emitters = new List<ModParticleEmitter>
							{
								new ModParticleEmitter
								{
									Name = "body", ImageId = "IMAGE_PARTICLES", ImageRow = 0, ImageCol = 0,
									EmitterType = ModParticleEmitterType.Circle, SpawnMinActive = 2, SpawnMaxActive = 6,
									SystemDuration = new List<ModKeyframe> { new ModKeyframe { Time = 0f, Value = 5f } },
									LaunchSpeed = 0.4f, LaunchAngle = 30f, EmitterOffsetX = 5f, EmitterBoxX = 12f
								}
							}
						};
					};
					ModParticleDefinition native = ModParticleRegistry.RegisterParticle(makeRecipe());
					Expect(native != null && native.IsActive && native.Id == "spark" && native.NamespacedId == Owner + ":spark"
						&& ReferenceEquals(ModParticleRegistry.GetParticleById("spark"), native)
						&& ReferenceEquals(ModParticleRegistry.GetParticleById(Owner + ":spark"), native)
						&& native.Emitters[0].ImageRow == 0 && native.Emitters[0].ImageCol == 0,
						ref passed, ref failed);
					using (ModContext.Activate(new ModOwner(OtherOwner, "ArtFxOther", typeof(ModArtAudioSelfTest).Assembly)))
					{
						Expect(ModParticleRegistry.GetParticleById("spark") == null && ModParticleRegistry.GetParticleById(Owner + ":spark") == native,
							ref passed, ref failed);
					}
					Expect(Rejects(delegate { ModParticleRegistry.RegisterParticle(null); })
						&& Rejects(delegate { ModParticleRegistry.RegisterParticle(new ModParticleDefinition { Id = "empty" }); })
						&& Rejects(delegate { ModParticleRegistry.RegisterParticle(new ModParticleDefinition { Id = "bad:", Emitters = new List<ModParticleEmitter> { new ModParticleEmitter() } }); })
						&& Rejects(delegate
						{
							ModParticleDefinition badRecipe = makeRecipe();
							badRecipe.Id = "badframes";
							badRecipe.Emitters[0].ImageFrames = 0;
							ModParticleRegistry.RegisterParticle(badRecipe);
						})
						&& Rejects(delegate
						{
							ModParticleDefinition badRecipe = makeRecipe();
							badRecipe.Id = "badspeed";
							badRecipe.Emitters[0].LaunchSpeed = float.NaN;
							ModParticleRegistry.RegisterParticle(badRecipe);
						}),
						ref passed, ref failed);
					ModParticleDefinition oldNative = native;
					ModParticleDefinition newNative = ModParticleRegistry.RegisterParticle(makeRecipe());
					Expect(ReferenceEquals(ModParticleRegistry.GetParticleById("spark"), newNative) && newNative.IsActive,
						ref passed, ref failed);
					Expect(ModParticleApi.SpawnParticle("missing.recipe", 1, 2) == 0 && !ModParticleApi.IsParticleAlive(0)
						&& !ModParticleApi.KillParticle(0) && !ModParticleApi.KillParticle(int.MaxValue),
						ref passed, ref failed);
					ModParticleRegistry.RegisterParticle(makeRecipe());
					ModParticleRegistry.RemoveParticlesByOwner(Owner);
					Expect(ModParticleRegistry.GetParticleById(Owner + ":spark") == null && !ModParticleRegistry.UnregisterParticle("spark"),
						ref passed, ref failed);
					ModParticleDefinition disposable = makeRecipe();
					disposable.Id = "disposable";
					ModParticleRegistry.RegisterParticle(disposable);
					Expect(ModParticleRegistry.UnregisterParticle("disposable") && !disposable.IsActive
						&& ModParticleRegistry.GetParticleById("disposable") == null,
						ref passed, ref failed);

					// ---- overlay widgets: press callback, keyboard editing, visibility, bulk cleanup ----
					int clicks = 0;
					int button = ModUIApi.AddButton(new ModButtonSpec
					{
						X = 100, Y = 100, Width = 120, Height = 36, Text = "OK", WantsFocus = true,
						OnClick = delegate { clicks++; }
					});
					Expect(button > 0 && ModUIApi.HandleTouchBegan(110f, 110f) && clicks == 1
						&& ModUIApi.HandleTouchEnded(110f, 110f) && ModUIApi.HandleKey(13) && clicks == 2,
						ref passed, ref failed);
					Expect(ModUIApi.SetWidgetVisible(button, false) && !ModUIApi.HandleTouchBegan(110f, 110f)
						&& ModUIApi.SetWidgetVisible(button, true) && !ModUIApi.HandleTouchBegan(5f, 5f),
						ref passed, ref failed);
					string submitted = null;
					int input = ModUIApi.AddTextInput(new ModTextInputSpec
					{
						X = 100, Y = 150, Width = 200, Height = 34, InitialText = "ab", Placeholder = "type",
						OnSubmit = delegate(string text) { submitted = text; return true; }
					});
					Expect(input > 0 && ModUIApi.HandleTouchBegan(110f, 160f) && ModUIApi.HandleKey((int)'c')
						&& ModUIApi.HandleKey(8) && ModUIApi.HandleKey((int)'d') && ModUIApi.WidgetText(input) == "abd"
						&& ModUIApi.HandleKey(13) && submitted == "abd" && ModUIApi.FocusedHandle == 0
						&& ModUIApi.HandleTouchEnded(110f, 160f), ref passed, ref failed);
					int selected = -1;
					int list = ModUIApi.AddList(new ModListSpec
					{
						X = 300, Y = 50, Width = 200, Height = 100, RowHeight = 30, Title = "Rows",
						Items = new[] { "one", "two", "three", "four", "five" }, OnSelect = delegate(int i) { selected = i; }
					});
					Expect(list > 0 && ModUIApi.HandleTouchBegan(330f, 90f) && selected == 0
						&& ModUIApi.HandleTouchMoved(330f, 60f) && ModUIApi.HandleTouchEnded(330f, 60f),
						ref passed, ref failed);
					int clickedIndex = -1;
					int dialog = ModDialogApi.OpenDialog(new ModDialogSpec
					{
						Title = "Choice", Width = 200, Height = 120, Centered = false,
						ButtonLabels = new[] { "A", "B" }, OnButton = delegate(int i) { clickedIndex = i; }
					});
					Expect(dialog > 0 && ModDialogApi.OpenDialogCount == 1
						&& ModUIApi.HandleTouchBegan(110f, 75f) && clickedIndex == 1 && ModDialogApi.OpenDialogCount == 0,
						ref passed, ref failed);
					ModDialogApi.OpenDialog(new ModDialogSpec { Title = "X", Width = 100, Height = 80 });
					ModDialogApi.CloseAllByOwner(Owner);
					ModUIApi.ClearWidgetsByOwner(Owner);
					ModUIApi.ResetInputStateForTest();
					Expect(ModDialogApi.OpenDialogCount == 0 && ModUIApi.WidgetCount == 0
						&& !ModUIApi.RemoveWidget(button) && !ModUIApi.SetWidgetVisible(input, false),
						ref passed, ref failed);

					// ---- native widget touch drag: one coordinate conversion and a sticky captured target ----
					Sexy.WidgetManager nativeManager = new Sexy.WidgetManager(null);
					nativeManager.Resize(800, 600);
					NativeDragProbeWidget probe = new NativeDragProbeWidget { mX = 100, mY = 200, mWidth = 80, mHeight = 60 };
					probe.mWidgetManager = nativeManager;
					nativeManager.mWidgets.AddLast(probe);
					nativeManager.TouchBegan(new Sexy._Touch { location = new Sexy.CGPoint(120f, 230f) });
					Sexy._Touch drag = new Sexy._Touch { location = new Sexy.CGPoint(150f, 250f), previousLocation = new Sexy.CGPoint(120f, 230f) };
					bool dragReturned = nativeManager.TouchDrag(drag);
					Sexy._Touch outsideDrag = new Sexy._Touch { location = new Sexy.CGPoint(400f, 400f), previousLocation = new Sexy.CGPoint(150f, 250f) };
					bool outsideReturned = nativeManager.TouchDrag(outsideDrag);
					nativeManager.TouchEnded(new Sexy._Touch { location = new Sexy.CGPoint(400f, 400f), previousLocation = new Sexy.CGPoint(150f, 250f) });
					Expect(dragReturned && outsideReturned && probe.DragCount == 2
						&& probe.LastX == 300 && probe.LastY == 200 && probe.EndCount == 1 && !nativeManager.TouchDrag(drag)
						&& !nativeManager.TouchDrag(outsideDrag),
						ref passed, ref failed);
					nativeManager.mWidgets.Clear();
					probe.Dispose();

					// ---- sounds: eager validation and lazy/missing decode staying silent ----
					ModSoundDefinition sound = ModSoundRegistry.RegisterSound(new ModSoundDefinition
					{
						Id = "zap", Path = "fx\\zap.wav", DefaultVolume = 2.5f
					});
					Expect(sound.OwnerId == Owner && sound.NamespacedId == Owner + ":zap" && sound.Path == "fx/zap.wav"
						&& sound.DefaultVolume == 1f && sound.IsActive && ReferenceEquals(ModSoundRegistry.GetSoundById("zap"), sound),
						ref passed, ref failed);
					ModSoundDefinition quiet = ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "quiet", Path = "fx/a.wav", DefaultVolume = -1f });
					Expect(quiet.DefaultVolume == 0f, ref passed, ref failed);
					Expect(Rejects(delegate { ModSoundRegistry.RegisterSound(null); })
						&& Rejects(delegate { ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "bad", Path = "../escape.wav" }); })
						&& Rejects(delegate { ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "bad", Path = "fx/a.ogg" }); })
						&& Rejects(delegate { ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "bad", Path = "fx/missing.wav" }); })
						&& Rejects(delegate { ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "bad", Path = "fx/a.wav", DefaultVolume = float.NaN }); }),
						ref passed, ref failed);

					ModSoundDefinition oldSound = sound;
					ModSoundDefinition newSound = ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "zap", Path = "fx/new.wav" });
					Expect(!oldSound.IsActive && newSound.IsActive && ReferenceEquals(ModSoundRegistry.GetSoundById("zap"), newSound),
						ref passed, ref failed);

					bool audioDidNotThrow = true;
					try
					{
						ModAudioApi.Play("zap", 1.5f, 0.5f);
						ModAudioApi.Play(null);
						ModAudioApi.Play("not.registered");
						ModAudioApi.StopAll("zap");
						ModAudioApi.Tick(0.016f);
					}
					catch { audioDidNotThrow = false; }
					Expect(audioDidNotThrow && !ModAudioApi.IsPlaying("zap") && !ModAudioApi.IsPlaying("not.registered"),
						ref passed, ref failed);
					Expect(ModSoundRegistry.UnregisterSound("zap") && !ModSoundRegistry.UnregisterSound("zap")
						&& ModSoundRegistry.GetSoundById("zap") == null,
						ref passed, ref failed);
					ModSoundRegistry.RemoveSoundsByOwner(Owner);
					Expect(ModSoundRegistry.GetSoundById(Owner + ":quiet") == null && ModSoundRegistry.GetSoundIdsByOwner(Owner).Length == 0,
						ref passed, ref failed);

					// ---- music: invalid/missing input fails softly; no voices or device assumed ----
					bool musicRejectedBad = !ModMusicApi.LoadMusic("bad", "../escape.wav")
						&& !ModMusicApi.LoadMusic("bad.ext", "not-audio.txt")
						&& !ModMusicApi.LoadMusic("missing", "not-there.wav")
						&& !ModMusicApi.LoadMusic("", "not-there.wav");
					bool musicNoThrow = true;
					try
					{
						ModMusicApi.PlayMusic("missing");
						ModMusicApi.PauseMusic();
						ModMusicApi.ResumeMusic();
						ModMusicApi.SetMusicVolume(float.NaN);
						ModMusicApi.SetMusicVolume(1f);
						ModMusicApi.StopMusic();
						ModMusicApi.UnloadMusic("missing");
						ModAudioApi.Tick(0.016f);
					}
					catch { musicNoThrow = false; }
					Expect(musicRejectedBad && musicNoThrow && !ModMusicApi.IsMusicPlaying("missing"), ref passed, ref failed);

					// ---- particles: burst lifecycle, continuous emitter, bounds, replacement and cleanup ----
					ModParticleEffectDefinition burst = ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition
					{
						Id = "burst", MinParticles = 3, MaxParticles = 3, MinDurationMs = 100, MaxDurationMs = 100,
						EmissionRatePerSecond = 0f, MinSpeed = 20, MaxSpeed = 20, DragPerSecond = 0f,
						MinStartSize = 4f, MaxStartSize = 4f, EndSizeScale = 1f
					});
					Expect(burst.Id == "burst" && ReferenceEquals(ModEffects.GetParticleEffect("burst"), burst)
						&& ModEffects.DoesEffectExist("burst") && !ModEffects.DoesEffectExist("not.registered"),
						ref passed, ref failed);
					Expect(Rejects(delegate { ModEffects.RegisterParticleEffect(null); })
						&& Rejects(delegate { ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition { Id = "" }); })
						&& Rejects(delegate { ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition { Id = "bad:" }); }),
						ref passed, ref failed);

					int handle = ModEffects.PlayParticleEffect("burst", 100f, 100f);
					Expect(handle > 0 && ModEffects.IsEffectAlive(handle) && ModEffects.UpdateEffectPosition(handle, 120f, 130f),
						ref passed, ref failed);
					ModEffects.Advance(0.05f);
					Expect(ModEffects.IsEffectAlive(handle), ref passed, ref failed);
					ModEffects.Advance(0.06f);
					Expect(!ModEffects.IsEffectAlive(handle) && !ModEffects.StopEffect(handle), ref passed, ref failed);

					int stopped = ModEffects.PlayParticleEffect("burst", 0f, 0f);
					Expect(stopped > 0 && ModEffects.StopEffect(stopped) && !ModEffects.StopEffect(stopped) && !ModEffects.IsEffectAlive(stopped),
						ref passed, ref failed);
					Expect(ModEffects.PlayParticleEffect("not.registered", 0f, 0f) == 0 && ModEffects.StartTrailEffect("not.registered", 0f, 0f) == 0
						&& !ModEffects.UpdateEffectPosition(0, 0f, 0f) && !ModEffects.StopEffect(0) && !ModEffects.IsEffectAlive(0),
						ref passed, ref failed);

					ModParticleEffectDefinition trail = ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition
					{
						Id = "trail", EmissionRatePerSecond = 100f, EmitDurationMs = 100, MinParticles = 1, MaxParticles = 1,
						MinDurationMs = 200, MaxDurationMs = 200, MinSpeed = 0, MaxSpeed = 0, DragPerSecond = 0f,
						MinStartSize = 2f, MaxStartSize = 2f, EndSizeScale = 1f
					});
					int trailHandle = ModEffects.StartTrailEffect("trail", 10f, 20f);
					ModEffects.Advance(0.05f);
					bool trailAliveWhileEmitting = ModEffects.IsEffectAlive(trailHandle);
					ModEffects.Advance(0.06f);
					bool trailAliveAfterEmissionEnded = ModEffects.UpdateTrailEffect(trailHandle, 30f, 40f) && ModEffects.IsEffectAlive(trailHandle);
					ModEffects.Advance(0.1f);
					Expect(trail.EmissionRatePerSecond == 100f && trail.EmitDurationMs == 100 && trailHandle > 0 && trailAliveWhileEmitting
						&& trailAliveAfterEmissionEnded && !ModEffects.IsEffectAlive(trailHandle) && !ModEffects.StopTrailEffect(trailHandle),
						ref passed, ref failed);
					int stopTrailHandle = ModEffects.StartTrailEffect("trail", 30f, 40f);
					Expect(stopTrailHandle > 0 && ModEffects.IsEffectAlive(stopTrailHandle) && ModEffects.StopTrailEffect(stopTrailHandle)
						&& !ModEffects.IsEffectAlive(stopTrailHandle),
						ref passed, ref failed);

					ModParticleEffectDefinition bad = new ModParticleEffectDefinition
					{
						Id = "sanitize", MinParticles = 1000, MaxParticles = 1, MinDurationMs = 0, MaxDurationMs = -5,
						MinSpeed = 50, MaxSpeed = 10, MinAngleDegrees = float.NaN, MaxAngleDegrees = float.NaN,
						MinStartSize = float.NaN, MaxStartSize = float.NaN, EndSizeScale = float.PositiveInfinity,
						Gravity = float.NaN, DragPerSecond = float.NaN, MinSpinDegreesPerSecond = float.NaN,
						MaxSpinDegreesPerSecond = float.NaN, EmissionRatePerSecond = float.NaN, EmitDurationMs = -10
					};
					ModParticleEffectDefinition clean = ModEffects.RegisterParticleEffect(bad);
					Expect(clean.MinDurationMs == 1 && clean.MaxDurationMs == 1 && clean.MinParticles == 500 && clean.MaxParticles == 500
						&& clean.MaxSpeed == 50 && clean.MinAngleDegrees == 0f && clean.MaxAngleDegrees == 0f
						&& clean.MinStartSize == 0f && clean.MaxStartSize == 0f && clean.EndSizeScale == 1f
						&& clean.Gravity == 0f && clean.DragPerSecond == 0f && clean.MinSpinDegreesPerSecond == 0f
						&& clean.MaxSpinDegreesPerSecond == 0f && clean.EmissionRatePerSecond == 0f && clean.EmitDurationMs == 0,
						ref passed, ref failed);

					ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition { Id = "replace", MinParticles = 1, MaxParticles = 1, MinDurationMs = 50, MaxDurationMs = 50 });
					int oldInstance = ModEffects.PlayParticleEffect("replace", 0f, 0f);
					ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition { Id = "replace", MinParticles = 1, MaxParticles = 1, MinDurationMs = 50, MaxDurationMs = 50 });
					Expect(oldInstance > 0 && ModEffects.IsEffectAlive(oldInstance) && ModEffects.UnregisterParticleEffect("replace")
						&& !ModEffects.UnregisterParticleEffect("replace") && !ModEffects.DoesEffectExist("replace")
						&& ModEffects.StopEffect(oldInstance),
						ref passed, ref failed);

					ModEffects.RegisterParticleEffect(new ModParticleEffectDefinition { Id = "owned", MinParticles = 1, MaxParticles = 1 });
					int ownedInstance = ModEffects.PlayParticleEffect("owned", 0f, 0f);
					ModEffects.RemoveByOwner(Owner);
					Expect(ownedInstance > 0 && !ModEffects.IsEffectAlive(ownedInstance) && !ModEffects.DoesEffectExist("owned")
						&& ModEffects.GetParticleEffectIds(Owner).Length == 0,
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
				Cleanup();
			}
			bool ok = failed == 0;
			theReport.AppendLine("美术/特效/音频 API 自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)"
				+ (error != null ? " [" + error + "]" : (failed > 0 ? " [failed checks " + sFailedChecks + "]" : "（注册校验与隔离 / 热替换与清理 / 粒子生命周期 / 原生拖拽坐标与释放 / 无音频设备时安全降级）")));
			return ok;
		}

		private static void Cleanup()
		{
			try { ModArtRegistry.RemoveArtsByOwner(Owner); ModArtRegistry.RemoveArtsByOwner(OtherOwner); } catch { }
			try { ModSoundRegistry.RemoveSoundsByOwner(Owner); ModSoundRegistry.RemoveSoundsByOwner(OtherOwner); } catch { }
			try { ModEffects.RemoveByOwner(Owner); ModEffects.RemoveByOwner(OtherOwner); } catch { }
			try { ModMusicApi.UnloadAllByOwner(Owner); ModMusicApi.UnloadAllByOwner(OtherOwner); } catch { }
		}

		private sealed class NativeDragProbeWidget : Sexy.Widget
		{
			public int DragCount;
			public int EndCount;
			public int LastX;
			public int LastY;

			public override void TouchMoved(Sexy._Touch theTouch)
			{
				DragCount++;
				LastX = (int)theTouch.location.X;
				LastY = (int)theTouch.location.Y;
				base.TouchMoved(theTouch);
			}

			public override void TouchEnded(Sexy._Touch theTouch)
			{
				EndCount++;
				base.TouchEnded(theTouch);
			}
		}
	}
}
