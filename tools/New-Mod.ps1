# ============================================================================
# P0.5 MOD 脚手架：生成一个编译即通过、带所有权/工具包/版本声明的 add_all 生态最小工程。
# 用法（仓库根目录）：
#   pwsh -File tools\New-Mod.ps1 -Id my_mod -Name "我的模组" [-Depends add_all,add_all_demo] [-WithKit]
# 产物：Mods\Samples\<PascalId>\{<Id>Mod.csproj, mod.json, <Id>Mod.cs}
# ============================================================================
param(
    [Parameter(Mandatory = $true)][string]$Id,
    [string]$Name = '',
    [string[]]$Depends = @('add_all'),
    [string]$OutputDir = '',
    [switch]$WithKit
)
$ErrorActionPreference = 'Stop'
if ($Id -notmatch '^[a-z][a-z0-9_]{1,31}$') { throw "Id 必须为 2~32 位小写字母/数字/下划线且以字母开头: $Id" }
if ([string]::IsNullOrWhiteSpace($Name)) { $Name = $Id }
$root = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir = Join-Path $root ("Mods\Samples\" + (($Id -split '_' | ForEach-Object { if ($_.Length -gt 0) { $_.Substring(0,1).ToUpper() + $_.Substring(1) } }) -join '')) }
elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir = Join-Path $root $OutputDir }
if (Test-Path $OutputDir) { throw "目标目录已存在: $OutputDir" }
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

$nsParts = ($Id -split '_' | Where-Object { $_.Length -gt 0 } | ForEach-Object { $_.Substring(0,1).ToUpper() + $_.Substring(1) })
$ns = $nsParts -join ''
$asm = $ns + 'Mod'
$relRoot = [System.IO.Path]::GetRelativePath($OutputDir, $root)
$depList = @($Depends | Where-Object { $_ } | ForEach-Object { '"' + $_ + '"' }) -join ', '
$kitRef = ''
if ($WithKit) {
$kitRef = @"
    <ProjectReference Include="$relRoot\Mods\Official\API\addAllKit\AddAllKit.csproj">
      <Private>true</Private>
      <ReferenceOutputAssembly>true</ReferenceOutputAssembly>
    </ProjectReference>

"@
}
$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netcoreapp3.1</TargetFramework>
    <AssemblyName>$asm</AssemblyName>
    <RootNamespace>$ns</RootNamespace>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$relRoot\DotNETPvZ_DX_PC\DotNETPvZ_DX_PC.csproj">
      <Private>false</Private>
      <ReferenceOutputAssembly>true</ReferenceOutputAssembly>
    </ProjectReference>
    <ProjectReference Include="$relRoot\Mods\Official\API\addAll\addAll.csproj">
      <Private>false</Private>
      <ReferenceOutputAssembly>true</ReferenceOutputAssembly>
    </ProjectReference>
$kitRef  </ItemGroup>
</Project>
"@

$modJson = @"
{
  "id": "$Id",
  "name": "$Name",
  "version": "0.1.0",
  "assembly": "$asm.dll",
  "order": 20,
  "author": "MOD 作者",
  "description": "在此准确描述本 MOD 的用途与实际内容（遵循 Mods\\MOD_AUTHORING_RULES.md）。",
  "dependencies": [$depList]
}
"@

$kitUsing = ''
if ($WithKit) { $kitUsing = "using PvZ.Modding.AddAllKit;`r`n" }
$kitBody = ''
if ($WithKit) {
$kitBody = @"
			sLogger = AddAllKit.Log.Create("$Id");
			AddAllKit.Lifecycle.OnUnload(delegate
			{
				// 在此撤销工具包/引擎未自动清理的订阅或外部资源。
				if (sLogger != null) sLogger.Info("Lifecycle.OnUnload：清理完成");
			});
			// 可选：一键绑定配置（自动读取持久化初值并在改动时保存）。
			// BoolBinding toggle = AddAllKit.Config.BindToggle("$Id.example_toggle", "示例开关", false, delegate(bool on) { sLogger.Info("开关=" + on); });
			// 可选：按 MOD/玩家隔离的 JSON 存储。
			// ModStorage state = AddAllKit.Storage.Open("data");
			sLogger.Info("$Id 已加载；API=" + AddAllApi.Version + "；自检=" + AddAllKit.Verify.Check().Summary);

"@
} else {
$kitBody = @"
			Console.WriteLine("[$Id] 已加载；add_all API=" + AddAllApi.Version);
			// 可选：添加行为配方/日志/配置/存储工具包引用（ProjectReference addAllKit.csproj + mod.json 无需额外 dependency）。
			// AddAll.EnsureApi(2, 1);

"@
}
$cs = @"
using System;
using System.Runtime.CompilerServices;
using Lawn.Modding;
using PvZ.Modding.AddAll;
$kitUsing
[assembly: AddAllRequiresApi(2, 1)]

namespace $ns
{
	public static class ${asm}
	{
		private static bool sLoaded;
__LOGGER_FIELD__
		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
$kitBody			// 在此通过 AddAll.Content / AddAll.Levels / AddAll.Scene 注册你的内容。
			// 注册菜单示例（功能应只做本 MOD 声明的事）：
			// ModMenuRegistry.RegisterItem("$Id.status", "输出状态日志", delegate { sLogger.Info("status ok"); }, ModMenuScope.Menu);
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			if (!sLoaded) return;
			sLoaded = false;
			// 引擎会自动撤销 ModEvents/ModHooks/ModMenu/ModConfig/ModContent 中归属 $Id 的注册；
			// 若持有外部/非托管资源或工具包附加状态，请在此释放（应幂等）。
		}
	}
}
"@
if ($WithKit) { $loggerField = "`t`tprivate static ModLogger sLogger;" } else { $loggerField = "`t`t// 若启用 add_all_kit 可声明：private static ModLogger sLogger;" }
$cs = $cs.Replace('__LOGGER_FIELD__', $loggerField)

Set-Content (Join-Path $OutputDir ($asm + '.csproj')) $csproj -Encoding UTF8
Set-Content (Join-Path $OutputDir 'mod.json') $modJson -Encoding UTF8
Set-Content (Join-Path $OutputDir ($asm + '.cs')) $cs -Encoding UTF8
# MOD 资源目录（按需放入 PNG/JPG、WAV/MP3/WMA；空目录无需提交）。
foreach ($assetDir in @('art\images', 'art\sounds', 'art\music')) {
    New-Item -ItemType Directory -Path (Join-Path $OutputDir $assetDir) -Force | Out-Null
}
Write-Host "已生成脚手架: $OutputDir" -ForegroundColor Green
Write-Host "下一步：1) 编辑 $asm.cs 注册内容；2) 将工程加入 tools\build_mod_samples.ps1；3) dotnet build 并运行 --mod-verify。"
