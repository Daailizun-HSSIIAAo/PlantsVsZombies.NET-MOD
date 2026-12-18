using System;

namespace Lawn.Modding
{
	/// <summary>
	/// 程序集级标记：表示该程序集（LAWN.dll）已被 tools\ModPrepatch 在构建期
	/// 注入补丁型 MOD 的 Harmony 补丁 IL（Android 路径，运行时不支持 Reflection.Emit）。
	/// 仅供预补丁工具的幂等检查使用，无运行时语义。
	/// </summary>
	[AttributeUsage(AttributeTargets.Assembly)]
	internal sealed class PrepatchMarkerAttribute : Attribute
	{
	}
}