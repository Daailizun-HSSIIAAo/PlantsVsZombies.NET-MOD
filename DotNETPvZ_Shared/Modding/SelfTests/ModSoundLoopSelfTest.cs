using System;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework.Audio;

namespace Lawn.Modding
{
	internal static class ModSoundLoopSelfTest
	{
		private static readonly string Owner = "sound_loop_selftest" + "_" + System.Guid.NewGuid().ToString("N");

		// 无头验证机可能没有音频播放设备（SoundEffectInstance.Play 会抛异常）；注入状态机验证真实的句柄/暂停/恢复/停止逻辑。
		private sealed class FakeVoice : IModSoundVoice
		{
			public float Pitch { get; set; }
			public float Volume { get; set; }
			public float Pan { get; set; }
			public bool IsLooped { get; set; }
			public SoundState State { get; private set; }
			public void Play() { this.State = SoundState.Playing; }
			public void Pause() { if (this.State == SoundState.Playing) this.State = SoundState.Paused; }
			public void Resume() { if (this.State == SoundState.Paused) this.State = SoundState.Playing; }
			public void Stop() { this.State = SoundState.Stopped; }
			public void Dispose() { this.State = SoundState.Stopped; }
		}

		private static byte[] MakeWave(int sampleRate, int milliseconds, double frequency)
		{
			int samples = sampleRate * milliseconds / 1000;
			int dataBytes = samples * 2;
			using (MemoryStream ms = new MemoryStream(44 + dataBytes))
			using (BinaryWriter w = new BinaryWriter(ms))
			{
				w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + dataBytes); w.Write(Encoding.ASCII.GetBytes("WAVE"));
				w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
				w.Write(Encoding.ASCII.GetBytes("data")); w.Write(dataBytes);
				for (int i = 0; i < samples; i++) { double fade = i < 80 ? i / 80.0 : (samples - i < 80 ? (samples - i) / 80.0 : 1.0); w.Write((short)(Math.Sin(2.0 * Math.PI * frequency * i / sampleRate) * 1800.0 * fade)); }
				w.Flush(); return ms.ToArray();
			}
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> Expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			string root = Path.Combine(ModLoader.ModsDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"), Owner);
			try
			{
				string dir = Path.Combine(root, "art", "sounds"); Directory.CreateDirectory(dir);
				File.WriteAllBytes(Path.Combine(dir, "loop.wav"), MakeWave(8000, 250, 220.0));
				using (ModContext.Activate(new ModOwner(Owner, "SoundLoopSelfTest", typeof(ModSoundLoopSelfTest).Assembly)))
				{
					ModSoundRegistry.RegisterSound(new ModSoundDefinition { Id = "loop", Path = "loop.wav", DefaultVolume = 0.8f });
					Expect(ModAudioApi.PlayLoop("missing") == 0 && !ModAudioApi.StopLoop(0) && !ModAudioApi.PauseLoop(0) && !ModAudioApi.ResumeLoop(0) && !ModAudioApi.SetLoopVolume(0, 1f) && !ModAudioApi.IsLoopAlive(0), "loop invalid/unregistered safe failure");
					ModSoundRegistry.SetVoiceFactoryForSelfTest(delegate(SoundEffect unused) { return new FakeVoice(); });
					int h = ModAudioApi.PlayLoop("loop", 1.25f, 0.5f);
					Expect(h > 0 && ModAudioApi.IsLoopAlive(h) && ModAudioApi.IsLoopPlaying(h) && !ModAudioApi.IsLoopPaused(h), "loop starts playing with handle");
					ModAudioApi.Play("loop");
					Expect(ModAudioApi.IsLoopAlive(h) && ModAudioApi.IsLoopPlaying(h), "one-shot voice does not disturb loop");
					Expect(ModAudioApi.PauseLoop(h) && ModAudioApi.IsLoopAlive(h) && ModAudioApi.IsLoopPaused(h) && !ModAudioApi.IsLoopPlaying(h), "pause keeps handle alive");
					Expect(ModAudioApi.ResumeLoop(h) && ModAudioApi.IsLoopPlaying(h) && !ModAudioApi.IsLoopPaused(h), "resume continues playing");
					Expect(ModAudioApi.SetLoopVolume(h, 0.25f) && ModAudioApi.SetLoopPitch(h, 0.75f) && ModAudioApi.SetLoopPan(h, -0.5f) && ModAudioApi.IsLoopPlaying(h), "live volume/pitch/pan updates");
					Expect(ModAudioApi.StopLoop(h) && !ModAudioApi.IsLoopAlive(h) && !ModAudioApi.IsLoopPlaying(h) && !ModAudioApi.StopLoop(h), "stop releases handle exactly once");
					int h2 = ModAudioApi.PlayLoop("loop");
					Expect(h2 > 0 && h2 != h && ModAudioApi.IsLoopPlaying(h2), "new loop gets fresh handle");
					ModAudioApi.StopLoops("loop");
					Expect(!ModAudioApi.IsLoopAlive(h2), "StopLoops stops matching loops");
					int h3 = ModAudioApi.PlayLoop("loop");
					Expect(h3 > 0 && ModAudioApi.IsLoopPlaying(h3), "loop before owner cleanup");
					ModSoundRegistry.RemoveSoundsByOwner(Owner);
					Expect(!ModAudioApi.IsLoopAlive(h3) && !ModAudioApi.IsLoopPlaying(h3), "owner removal stops and invalidates loop");
				}
			}
			catch (Exception ex) { failed++; fail = ex.GetType().Name + ": " + ex.Message; }
			finally
			{
				try { ModSoundRegistry.SetVoiceFactoryForSelfTest(null); } catch { }
				try { ModAudioApi.StopLoops(); } catch { }
				try { ModSoundRegistry.RemoveSoundsByOwner(Owner); } catch { }
				try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
			}
			theReport.AppendLine("MOD 循环音效 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail != null ? " [" + fail + "]" : "（PlayLoop句柄 / 循环与一次性隔离 / 暂停恢复 / 音量音高声道 / 精确停止 / StopLoops / 注销与owner清理停止）"));
			return failed == 0;
		}
	}
}
