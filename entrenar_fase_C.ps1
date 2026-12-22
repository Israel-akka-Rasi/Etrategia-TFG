# Entrenamientos de la fase C, uno detrás de otro.
#
# Uso, desde la carpeta del proyecto y con el entorno activado:
#   .\entrenar_fase_C.ps1 sac                  -> sac_v9_seed1, sac_v9_seed2 y sac_v9_seed3
#   .\entrenar_fase_C.ps1 selfplay             -> ppo_sp_v9_seed1, ppo_sp_v9_seed2 y ppo_sp_v9_seed3
#   .\entrenar_fase_C.ps1 a2c                  -> a2c_v9_seed1, a2c_v9_seed2 y a2c_v9_seed3 (a2c_rts.py)
#   .\entrenar_fase_C.ps1 reinforce            -> reinforce_v9_seed1, 2 y 3 (a2c_rts.py --monte-carlo)
#   .\entrenar_fase_C.ps1 es                   -> es_v9_seed1, es_v9_seed2 y es_v9_seed3 (neuroevolucion_rts.py)
#   .\entrenar_fase_C.ps1 sac -Semillas 1      -> solo esa semilla (la prueba)
#
# Condiciones comunes (las mismas que PPO v9 y DQN): ejecutable v9, 4 ejecutables,
# velocidad x20, 300 fps y sin gráficos.
# Cada ejecución escribe su salida en registros\fase_C\fase_C_<run-id>.txt.
# Las configuraciones de ML-Agents están en configs\.
# Si una ejecución ya existe en results\, se relanza con --resume: continúa si se
# cortó y termina enseguida si ya había llegado a los 500.000 pasos.

param(
    [Parameter(Mandatory = $true)][ValidateSet("sac", "selfplay", "a2c", "reinforce", "es")][string]$Algoritmo,
    [int[]]$Semillas = @(1, 2, 3)
)

$comun = @("--env=Builds/Entrenamiento/Estrategia-TFG", "--num-envs=4", "--time-scale=20",
           "--capture-frame-rate=300", "--no-graphics")
$carpetaSalidas = "registros\fase_C"
New-Item -ItemType Directory -Force -Path $carpetaSalidas | Out-Null

foreach ($s in $Semillas) {
    if ($Algoritmo -eq "a2c" -or $Algoritmo -eq "reinforce" -or $Algoritmo -eq "es") {
        # A2C, REINFORCE y neuroevolución son scripts propios (no mlagents-learn): mismas condiciones por defecto
        $modo = @()
        if ($Algoritmo -eq "es") { $script = "neuroevolucion_rts.py" } else { $script = "a2c_rts.py" }
        if ($Algoritmo -eq "reinforce") { $modo = @("--monte-carlo") }
        $runId  = "$($Algoritmo)_v9_seed$s"
        $salida = "$carpetaSalidas\fase_C_$runId.txt"
        $reanudar = @()
        if (Test-Path "results\$runId") { $reanudar = @("--resume") }
        Write-Host "$(Get-Date -Format 'dd/MM HH:mm')  Empieza $runId $reanudar (salida en $salida)"
        python $script "--run-id=$runId" "--seed=$s" @modo @reanudar *> $salida
        Write-Host "$(Get-Date -Format 'dd/MM HH:mm')  Termina $runId (código de salida $LASTEXITCODE)"
        continue
    }
    if ($Algoritmo -eq "sac") {
        $runId  = "sac_v9_seed$s"
        $config = "configs\config_sac.yaml"
        $extra  = @()
    } else {
        $runId  = "ppo_sp_v9_seed$s"
        $config = "configs\config_ppo_selfplay.yaml"
        # Dos agentes por área (equipos 0 y 1). Tiene que ir al final de la línea.
        $extra  = @("--env-args", "-bandos", "agente,agente")
    }

    $reanudar = @()
    if (Test-Path "results\$runId") { $reanudar = @("--resume") }

    $salida = "$carpetaSalidas\fase_C_$runId.txt"
    Write-Host "$(Get-Date -Format 'dd/MM HH:mm')  Empieza $runId $reanudar (salida en $salida)"
    mlagents-learn $config "--run-id=$runId" "--seed=$s" @comun @reanudar @extra *> $salida
    Write-Host "$(Get-Date -Format 'dd/MM HH:mm')  Termina $runId (código de salida $LASTEXITCODE)"
}
