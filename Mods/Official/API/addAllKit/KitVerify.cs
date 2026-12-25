using System;
using System.Collections.Generic;
using System.Reflection;
using Lawn.Modding;
using PvZ.Modding.AddAll;

namespace PvZ.Modding.AddAllKit
{
	public sealed class VerifyResult
	{
		public readonly List<string> Errors = new List<string>();
		public readonly List<string> Warnings = new List<string>();
		public bool Ok { get { return this.Errors.Count == 0; } }
		public string Summary { get { return (this.Ok ? "PASS" : "FAIL") + " (errors=" + this.Errors.Count + ", warnings=" + this.Warnings.Count + ")"; } }
		public override string ToString()
		{
			System.Text.StringBuilder sb = new System.Text.StringBuilder();
			sb.Append(this.Summary);
			foreach (string e in this.Errors) sb.Append("\n[ERROR] ").Append(e);
			foreach (string w in this.Warnings) sb.Append("\n[WARN] ").Append(w);
			return sb.ToString();
		}
	}

	public sealed class KitVerify
	{
		internal KitVerify() { }
		/// <summary>校验当前 MOD 的内容定义、形态引用与 API 版本；不抛异常，返回可读报告。</summary>
		public VerifyResult Check()
		{
			VerifyResult r = new VerifyResult();
			ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
			try { AddAllApi.EnsureApi(2, 2); }
			catch (Exception ex) { r.Errors.Add(ex.Message); }
			if (!AddAllApi.HasCapability("content.handles")) r.Errors.Add("当前 add_all API 缺少 content.handles 能力");
			foreach (ModProjectileDefinition p in ModContentRegistry.GetAllProjectileDefinitions())
			{
				if (p == null || !string.Equals(p.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase) || !p.IsActive) continue;
				if (string.IsNullOrEmpty(p.Id)) r.Errors.Add("projectile 缺少 Id");
				if (p.Name == null) r.Warnings.Add("projectile " + p.Id + " 缺少 Name");
				if (p.Damage < 0) r.Errors.Add("projectile " + p.Id + " Damage 不能为负: " + p.Damage);
				if (p.VisualType < 0 || p.VisualType > 100) r.Errors.Add("projectile " + p.Id + " VisualType 超出范围: " + p.VisualType);
				if (p.Behaviour == null) r.Warnings.Add("projectile " + p.Id + " 未绑定 Behaviour（仅数据驱动）");
			}
			foreach (ModPlantDefinition p in ModContentRegistry.GetAllPlantDefinitions())
			{
				if (p == null || !string.Equals(p.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase) || !p.IsActive) continue;
				if (string.IsNullOrEmpty(p.Id)) r.Errors.Add("plant 缺少 Id");
				if (p.Name == null) r.Warnings.Add("plant " + p.Id + " 缺少 Name");
				if (p.MaxHealth <= 0) r.Errors.Add("plant " + p.Id + " MaxHealth 必须 >0");
				if (p.Cost < 0) r.Errors.Add("plant " + p.Id + " Cost 不能为负");
				if (p.RefreshTime < 0) r.Errors.Add("plant " + p.Id + " RefreshTime 不能为负");
				if (p.VisualSeedType < 0 || p.VisualSeedType > 52) r.Errors.Add("plant " + p.Id + " VisualSeedType 超出原版 0..52: " + p.VisualSeedType);
				if (p.ProducesSun && (p.SunPerCycle <= 0 || p.SunInterval <= 0)) r.Errors.Add("plant " + p.Id + " 产阳光参数非法");
				if (p.AttackInterval > 0 && p.ProjectileType < 0) r.Warnings.Add("plant " + p.Id + " 声明 AttackInterval 但未设 ProjectileType，需由 Behaviour 自行发射");
				if (p.ProjectileType >= ModContentLimits.ProjectileBase && !ModContentRegistry.IsProjectileActive(p.ProjectileType)) r.Errors.Add("plant " + p.Id + " 引用未注册/停用子弹: " + p.ProjectileType);
				if (p.Behaviour == null) r.Warnings.Add("plant " + p.Id + " 未绑定 Behaviour（无自动行为）");
				int seed = ModContentRegistry.GetPlantSeedTypeById(p.Id);
				ModPlantFormDefinition[] forms = ModContentRegistry.GetPlantForms(seed);
				if (forms == null || forms.Length == 0) r.Errors.Add("plant " + p.Id + " 没有任何形态定义");
				else
				{
					for (int i = 0; i < forms.Length; i++)
					{
						ModPlantFormDefinition f = forms[i];
						if (f == null) { r.Errors.Add("plant " + p.Id + " form[" + i + "] 为 null"); continue; }
						if (f.Name == null) r.Warnings.Add("plant " + p.Id + " form[" + i + "] 缺少 Name");
						if (f.SunProduction > 0 && f.SunInterval <= 0) r.Errors.Add("plant " + p.Id + " form[" + i + "] SunInterval 必须 >0");
						if (f.AttackInterval < 0) r.Errors.Add("plant " + p.Id + " form[" + i + "] AttackInterval 不能为负");
						if (f.ProjectileType >= ModContentLimits.ProjectileBase && !ModContentRegistry.IsProjectileActive(f.ProjectileType)) r.Errors.Add("plant " + p.Id + " form[" + i + "] 引用未注册/停用子弹: " + f.ProjectileType);
					}
				}
			}
			foreach (ModZombieArchetypeDefinition z in ModContentRegistry.GetAllZombieDefinitions())
			{
				if (z == null || !string.Equals(z.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase) || !z.IsActive) continue;
				if (string.IsNullOrEmpty(z.Id)) r.Errors.Add("zombie 缺少 Id");
				if (z.HealthScale <= 0f || float.IsNaN(z.HealthScale) || float.IsInfinity(z.HealthScale)) r.Errors.Add("zombie " + z.Id + " HealthScale 必须为有限正数");
				if (z.SpeedScale <= 0f || float.IsNaN(z.SpeedScale) || float.IsInfinity(z.SpeedScale)) r.Errors.Add("zombie " + z.Id + " SpeedScale 必须为有限正数");
				if (z.BaseZombieType < 0) r.Errors.Add("zombie " + z.Id + " BaseZombieType 非法");
				if (z.ProjectileType >= ModContentLimits.ProjectileBase && !ModContentRegistry.IsProjectileActive(z.ProjectileType)) r.Errors.Add("zombie " + z.Id + " 引用未注册/停用子弹: " + z.ProjectileType);
				if (z.Behaviour == null) r.Warnings.Add("zombie " + z.Id + " 未绑定 Behaviour");
			}
			// v2 注册资源：按 owner 枚举并复用公共纯校验（不写注册表、不解码/构建引擎）。
			using (ModContext.Activate(owner))
			{
				foreach (string artId in ModArtRegistry.GetArtIdsByOwner(owner.Id))
				{
					ModArtDefinition artDef = ModArtRegistry.GetArtById(owner.Id + ":" + artId);
					if (artDef == null || !artDef.IsActive) { r.Errors.Add("art " + artId + " 无法解析为活跃定义"); continue; }
					if (string.IsNullOrEmpty(artDef.Name)) r.Warnings.Add("art " + artId + " 缺少 Name");
					try { ModArtRegistry.ValidateArtDefinition(artDef); }
					catch (Exception ex) { r.Errors.Add("art " + artId + ": " + ex.Message); }
				}
				foreach (string particleId in ModParticleRegistry.GetParticleIdsByOwner(owner.Id))
				{
					ModParticleDefinition particleDef = ModParticleRegistry.GetParticleById(owner.Id + ":" + particleId);
					if (particleDef == null || !particleDef.IsActive) { r.Errors.Add("particle " + particleId + " 无法解析为活跃定义"); continue; }
					if (string.IsNullOrEmpty(particleDef.Name)) r.Warnings.Add("particle " + particleId + " 缺少 Name");
					try { ModParticleRegistry.ValidateParticleDefinition(particleDef); }
					catch (Exception ex) { r.Errors.Add("particle " + particleId + ": " + ex.Message); }
					if (particleDef.Emitters == null) continue;
					for (int i = 0; i < particleDef.Emitters.Count; i++)
					{
						ModParticleEmitter em = particleDef.Emitters[i];
						if (em == null || string.IsNullOrWhiteSpace(em.ImageId)) { r.Errors.Add("particle " + particleId + " emitter[" + i + "] 缺少 imageId"); continue; }
						string imageId = em.ImageId.Trim();
						ModArtDefinition foreign = ModArtRegistry.GetArtById(imageId);
						if (foreign != null && !string.Equals(foreign.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase))
							r.Errors.Add("particle " + particleId + " emitter[" + i + "] imageId 不能引用其它 owner 的 art: " + imageId);
					}
				}
				foreach (string soundId in ModSoundRegistry.GetSoundIdsByOwner(owner.Id))
				{
					ModSoundDefinition soundDef = ModSoundRegistry.GetSoundById(owner.Id + ":" + soundId);
					if (soundDef == null || !soundDef.IsActive) { r.Errors.Add("sound " + soundId + " 无法解析为活跃定义"); continue; }
					if (string.IsNullOrEmpty(soundDef.Name)) r.Warnings.Add("sound " + soundId + " 缺少 Name");
					try { ModSoundRegistry.ValidateSoundDefinition(soundDef); }
					catch (Exception ex) { r.Errors.Add("sound " + soundId + ": " + ex.Message); }
				}
			}
			return r;
		}
	}
}
