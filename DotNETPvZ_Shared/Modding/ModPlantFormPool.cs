using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>
	/// 通用多形态切换池配置。未配置时保持旧版“所有官方方式共用整个 sForms 顺序循环”。
	/// 配置后可分别限定：选卡界面可带入的主形态、每个主形态下关卡内卡槽可选的次形态、以及长按植物时各形态所属的循环组。
	/// </summary>
	public sealed class ModPlantFormPoolDefinition
	{
		public string OwnerId = string.Empty;
		internal readonly HashSet<string> ContributorOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		/// <summary>选卡界面长按循环的主形态索引顺序；为空表示使用全部形态默认顺序。</summary>
		public int[] LoadoutForms;
		/// <summary>主形态索引 → 关卡内该主形态对应的卡槽可选次形态索引顺序；为空表示不启用分级，仍按全部形态循环。</summary>
		public Dictionary<int, int[]> SeedBankChildren = new Dictionary<int, int[]>();
		/// <summary>植物长按循环组（字段名 ClickGroups 为兼容保留）：每组是一组可相互循环的形态索引（包含起始次形态与其分支形态）。为空表示长按仍循环全部形态。</summary>
		public int[][] ClickGroups = new int[0][];
	}
}
