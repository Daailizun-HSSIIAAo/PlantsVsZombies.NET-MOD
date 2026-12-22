// ============================================================================
// 自定义地图注册表示例（只使用公开 API）
//   · lantern_pool：9 列 × 6 行，草坪/泳池/草坪各两行，使用原生泳池主题背景。
//   · roof_garden：7 列 × 5 行，全屋顶格，使用原生屋顶主题背景（仅前 7 列可操作）。
// 地图自动附带一个隐藏的空白关卡；玩家从 MOD 菜单进入，不需要再手写关卡。
// ============================================================================
using Lawn;
using Lawn.Modding;

namespace CustomMapDemo
{
	public static class CustomMapDemoMod
	{
		private const string PoolMapId = "lantern_pool";
		private const string RoofMapId = "roof_garden";
		private static bool sLoaded;
		private static string sRegisteredPoolId;
		private static string sRegisteredRoofId;

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;

			ModMapDefinition pool = ModMapRegistry.Register(new ModMapDefinition
			{
				Id = PoolMapId,
				Name = "自定义地图·标准泳池（9×6）",
				Backdrop = ModMapBackdrop.Pool,
				Columns = 9,
				Rows = 6,
				Cells = BuildPoolCells(9, 6),
				OnReady = delegate(object board) { }
			});
			sRegisteredPoolId = pool.Id;

			// 比原版少两列：格子、鼠标命中和种植范围只覆盖 7 列，未占用的背景区域不可操作。
			ModMapDefinition roof = ModMapRegistry.Register(new ModMapDefinition
			{
				Id = RoofMapId,
				Name = "自定义地图·窄屋顶（7×5）",
				Backdrop = ModMapBackdrop.Roof,
				Columns = 7,
				Rows = 5,
				Cells = BuildRoofCells(7, 5),
				OnReady = delegate(object board) { }
			});
			sRegisteredRoofId = roof.Id;

			ModMenuRegistry.RegisterItem("custom_map_demo.pool", "自定义地图·标准泳池（9×6）", delegate { ModMapRegistry.Launch(PoolMapId); }, ModMenuScope.Menu);
			ModMenuRegistry.RegisterItem("custom_map_demo.roof", "自定义地图·窄屋顶（7×5）", delegate { ModMapRegistry.Launch(RoofMapId); }, ModMenuScope.Menu);
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			// 地图、隐藏关卡与菜单项由引擎按 owner 自动清理；这里只重置示例状态。
			sLoaded = false;
			sRegisteredPoolId = null;
			sRegisteredRoofId = null;
		}

		private static ModMapCellType[] BuildPoolCells(int columns, int rows)
		{
			ModMapCellType[] cells = new ModMapCellType[columns * rows];
			for (int y = 0; y < rows; y++)
			{
				for (int x = 0; x < columns; x++)
				{
					// 第 2、3 行是两行水道，其余四行是草坪。
					cells[y * columns + x] = (y == 2 || y == 3) ? ModMapCellType.Pool : ModMapCellType.Grass;
				}
			}
			return cells;
		}

		private static ModMapCellType[] BuildRoofCells(int columns, int rows)
		{
			ModMapCellType[] cells = new ModMapCellType[columns * rows];
			for (int i = 0; i < cells.Length; i++) cells[i] = ModMapCellType.Roof;
			return cells;
		}
	}
}
