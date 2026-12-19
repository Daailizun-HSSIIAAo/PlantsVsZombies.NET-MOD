using System;
using System.IO;
using Lawn;
using Lawn.Modding;

namespace PlantStatusDemo
{
	/// <summary>示例：只作用于植物的减速状态 + 一个周期性对同行相邻植物施加状态的植物。</summary>
	public static class PlantStatusDemoMod
	{
		public const string ModId = "plant_status_demo";
		public const string SlowStatusId = ModId + ":frost_slow";
		private const string PlantLocalId = "frost_bell";
		private static string sLogPath;

		public static void OnModLoaded(ModInfo theInfo)
		{
			string modsDir = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsDir)) modsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			sLogPath = Path.Combine(modsDir, ModId, "plant_status_demo_log.txt");
			try
			{
				if (File.Exists(sLogPath)) File.Delete(sLogPath);
				// 1) 定义植物专属减速状态：SpeedMultiplier=0.5 表示植物作用速率减半（开火/产阳光/动画同步减速）。
				ModStatusDefinition slow = new ModStatusDefinition();
				slow.Id = PlantStatusDemoMod.SlowStatusId;
				slow.Name = "霜缚迟缓（植物减速）";
				slow.TargetEntity = ModStatusTarget.Plant;
				slow.DurationTicks = 420;
				slow.MaxStacks = 1;
				slow.StackMode = ModStatusStackMode.Refresh;
				slow.SpeedMultiplier = 0.5f;
				slow.TintR = 150; slow.TintG = 210; slow.TintB = 255;
				ModStatusRegistry.RegisterStatus(slow);
				// 2) 示例植物：不攻击，仅作为迟缓光环源，避免自己也被减速。
				ModPlantDefinition bell = new ModPlantDefinition();
				bell.Id = PlantLocalId;
				bell.Name = "霜铃花";
				bell.VisualSeedType = (int)SeedType.SEED_SNOWPEA;
				bell.Cost = 125;
				bell.RefreshTime = 500;
				bell.MaxHealth = 300;
				bell.AlwaysAvailable = true;
				bell.AttackInterval = 0;
				bell.ProjectileType = -1;
				bell.Behaviour = new FrostSlowAuraBehaviour();
				int seedId = ModContentRegistry.RegisterPlant(bell);
				Log("已注册植物 " + ModId + ":" + PlantLocalId + " 与状态 " + ModId + ":frost_slow (seedId=" + seedId + ")");
				ModStatusDefinition resolved;
				bool statusResolved = ModStatusRegistry.TryGetStatusDefinition(SlowStatusId, out resolved) && resolved != null && ReferenceEquals(resolved, slow);
				Log("状态 Id 自检: " + (statusResolved ? "通过" : "失败") + " (" + SlowStatusId + " 目标=" + (resolved != null ? resolved.TargetEntity.ToString() : "null") + " 倍率=" + (resolved != null ? resolved.SpeedMultiplier.ToString() : "null") + ")");
				Log("用法：选卡种下霜铃花，并在同行左右两格内再种任意攻击/产阳光植物；每 600 tick 霜铃花会给相邻植物施加 420 tick 的 0.5 倍速迟缓与蓝色着色，到期自动恢复。");
			}
			catch (Exception ex)
			{
				Log("初始化异常: " + ex);
			}
		}

		internal static void Log(string theMessage)
		{
			string line = DateTime.Now.ToString("HH:mm:ss") + " " + theMessage;
			try { Console.WriteLine("[plant_status_demo] " + theMessage); } catch { }
			try
			{
				if (string.IsNullOrEmpty(sLogPath)) return;
				Directory.CreateDirectory(Path.GetDirectoryName(sLogPath));
				File.AppendAllText(sLogPath, line + "\r\n");
			}
			catch { }
		}
	}

	/// <summary>每 600 tick 给同行左右两格内其它植物施加减速；被迟缓植物自身只获得 0.5 倍更新速率，光环植物不迟缓自己。</summary>
	internal sealed class FrostSlowAuraBehaviour : ModPlantBehaviour
	{
		private const int PulseIntervalTicks = 600;
		private const int InitialDelayTicks = 180;
		private const int RadiusCols = 2;

		public override void OnInitialize(ModPlantContext theCtx)
		{
			theCtx.Timer = InitialDelayTicks;
			PlantStatusDemoMod.Log("霜铃花光环就绪：将在 " + InitialDelayTicks + " tick 后释放首次迟缓脉冲");
		}

		public override void OnTick(ModPlantContext theCtx)
		{
			if (theCtx.Timer > 0) theCtx.Timer--;
			if (theCtx.Timer > 0) return;
			theCtx.Timer = PulseIntervalTicks;
			int sourceCol = theCtx.Col;
			int sourceRow = theCtx.Row;
			object sourcePlant = theCtx.Plant;
			if (sourcePlant == null || theCtx.Board == null) return;
			int applied = 0;
			ModSceneApi.ForEachPlant(theCtx.Board, view =>
			{
				if (!view.IsValid || view.Row != sourceRow || ReferenceEquals(view.Plant, sourcePlant)) return;
				if (Math.Abs(view.Col - sourceCol) > RadiusCols) return;
				if (ModStatusRegistry.ApplyStatus(view.Plant, PlantStatusDemoMod.SlowStatusId, -1, 1, sourcePlant)) applied++;
			});
			PlantStatusDemoMod.Log("霜铃花释放迟缓脉冲：影响 " + applied + " 株相邻植物");
		}
	}
}
