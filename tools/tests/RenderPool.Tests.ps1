#requires -Version 7.2
# Run each backend in a new pwsh process. No game or player store is opened.
param([Parameter(Mandatory)][string]$GameDir)
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath $GameDir).Path
[void][Reflection.Assembly]::LoadFrom((Join-Path $dir 'MonoGame.Framework.dll'))
$game=[Reflection.Assembly]::LoadFrom((Join-Path $dir 'LAWN.dll'))
$instance=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$static=[Reflection.BindingFlags]'Public,NonPublic,Static'
function New-PvzFixture([string]$Name) {
    [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($game.GetType($Name,$true))
}
$board=New-PvzFixture Lawn.Board
$slots=$board.GetType().GetField('aRenderList',$instance)
$itemType=$game.GetType('Lawn.RenderItem',$true)
$slots.SetValue($board, [Array]::CreateInstance($itemType,0))
$prepare=$board.GetType().GetMethod('PrepareRenderItems',$instance)
$payload=$itemType.GetField('mZombie',$instance)
$zombie=New-PvzFixture Lawn.Zombie
$previous=$null
foreach($count in @(2048,2049,8192,8193,50000,1,15000,0)) {
    $null=$prepare.Invoke($board,@($count))
    $list=$slots.GetValue($board)
    if ($list.Length -lt $count) { throw 'render list too short' }
    if ($previous -and $null -ne $payload.GetValue($previous)) { throw 'stale render payload' }
    if ($count) {
        $previous=$list[$count-1]
        if (!$previous) { throw 'empty slot after grow' }
        $payload.SetValue($previous,$zombie)
    }
}
$stable=$slots.GetValue($board)
for ($i=0;$i -lt 1000;$i++) { $null=$prepare.Invoke($board,@(3000)) }
if (![object]::ReferenceEquals($stable,$slots.GetValue($board))) {throw 'unnecessary resize'}
'PASS 50000 slots, stale payload cleared, stable for 1000 passes'

$holder=[Activator]::CreateInstance($game.GetType('Sexy.TodLib.TodParticleHolder',$true),$true)
$system=New-PvzFixture Sexy.TodLib.TodParticleSystem
$emitter=New-PvzFixture Sexy.TodLib.TodParticleEmitter
$system.mParticleHolder=$holder
$emitter.mParticleSystem=$system
$type=$game.GetType('Sexy.TodLib.TodParticle',$true)
$get=$type.GetMethod('GetNewTodParticle',$static)
$generation=$type.GetField('Generation',$instance)
$expected=$type.GetField('CrossFadeGeneration',$instance)
$resolve=$emitter.GetType().GetMethod('CrossFadeTarget',$static)
$owner=$get.Invoke($null,$null)
$other=$get.Invoke($null,$null)
$owner.mParticleEmitter=$emitter
$other.mParticleEmitter=$emitter
$holder.mParticles.Add($other)
$owner.mCrossFadeParticleID=$other
for ($i=0;$i -lt 1000;$i++) {
    $expected.SetValue($owner,$generation.GetValue($other))
    if (![object]::ReferenceEquals($other,$resolve.Invoke($null,@($owner)))) {throw 'live target missing'}
    $holder.mParticles.Clear()
    if ($null -ne $resolve.Invoke($null,@($owner))) {throw 'lost particle still referenced'}
    $other.PrepareForReuse()
    $new=$get.Invoke($null,$null)
    if (![object]::ReferenceEquals($new,$other)) {throw 'test did not reuse particle'}
    $new.mParticleEmitter=$emitter
    $holder.mParticles.Add($new)
    if ($null -ne $resolve.Invoke($null,@($owner))) {throw 'reused target wrongly accepted'}
}
'PASS 1000 particle reuse cycles and cross-fade guards'
