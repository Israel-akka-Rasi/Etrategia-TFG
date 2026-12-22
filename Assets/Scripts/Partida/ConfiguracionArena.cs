using UnityEngine;

// ============================================================================
// CONFIGURACIÓN DE LA ARENA DESDE EL EDITOR
// Ponlo en cualquier objeto de la escena para probar en el editor partidas con
// otros bandos (por ejemplo "agente,agente" o "agente,ia,ia") sin compilar.
// En un ejecutable solo actúa si se marca "aplicarEnEjecutable": normalmente la
// configuración llega por la línea de comandos (ver ConfigArena).
//
// Se ejecuta antes que el resto de scripts para que el mapa y los agentes se
// creen ya con la configuración correcta.
// ============================================================================
[DefaultExecutionOrder(-1000)]
public class ConfiguracionArena : MonoBehaviour
{
    [Header("Activación")]
    public bool aplicarEnEditor = true;
    public bool aplicarEnEjecutable = false;

    [Header("Bandos (uno por equipo, en orden)")]
    [Tooltip("agente | ia | jugador, separados por comas. Ej.: jugador,ia (juegas tú)  ·  agente,ia  ·  agente,agente  ·  agente,ia,ia,ia")]
    public string bandos = "agente,ia";
    [Tooltip("Opcional: nombre de cada jugador para el registro de resultados")]
    public string etiquetas = "";

    [Header("Registro de resultados")]
    [Tooltip("Opcional: CSV donde se añade una línea por partida")]
    public string salidaCsv = "";

    [Header("Recompensa del empate")]
    [Tooltip("Desmarcado: el empate vale lo mismo que la derrota (como en v9)")]
    public bool usarRecompensaEmpate = false;
    public float recompensaEmpate = 0f;

    void Awake()
    {
        bool aplicar = Application.isEditor ? aplicarEnEditor : aplicarEnEjecutable;
        if (!aplicar) return;

        ConfigArena.FijarDesdeEditor(bandos, etiquetas, salidaCsv, usarRecompensaEmpate, recompensaEmpate);
    }
}
