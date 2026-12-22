using UnityEngine;
using System.Collections.Generic;
using System.Globalization;

// ============================================================================
// GESTOR DE PARTIDA
// Controla el ciclo de una partida (un área): cuándo termina, quién gana y el
// reinicio. Desde la arena admite de 2 a 4 bandos:
//
//   - Un bando queda ELIMINADO cuando cae su castillo o cuando se arruina
//     (sin recursos, recolectores ni ejército; lo detecta su EntornoRL).
//   - La partida termina cuando solo queda un bando en pie (gana ese) o cuando
//     se agota el tiempo (empate entre los supervivientes).
//   - En un todos contra todos, los bandos eliminados se retiran del mapa y la
//     partida sigue entre los demás; se anota el orden de caída.
//
// Con agentes de aprendizaje, el gestor cierra el episodio de TODOS a la vez
// (cada uno cobra su recompensa final) y reinicia el área una sola vez. Antes
// lo hacía el propio agente, lo que con dos agentes reiniciaba la partida
// antes de que el segundo viera el final.
//
// Cada final de partida deja una línea "ARENA | ..." en el registro y, si se
// ha configurado, una fila en el CSV de resultados (ConfigArena).
// ============================================================================
public class GestorPartida : MonoBehaviour
{
    public static GestorPartida Instancia;

    [Header("Modo")]
    public bool modoEntrenamiento = false;          // true = reinicia solo, sin pausar ni UI (para entrenar)
    public bool regenerarMapaCadaEpisodio = false;  // false = mapa fijo (rápido). TODO: rama de regenerar mapa.

    [Header("Contenedor de objetos dinámicos")]
    // Las tropas y los edificios construidos nacen DENTRO de este objeto.
    // Al reiniciar lo vaciamos de golpe. Mantenlo en posición (0,0,0) y escala 1.
    public Transform contenedorDinamico;

    [Header("Límite de Episodio (entrenamiento)")]
    // Ninguna partida puede durar para siempre. Si se agota el tiempo, se declara
    // empate y se reinicia. Es imprescindible al entrenar: un agente que aún no
    // sabe atacar dejaría el episodio colgado indefinidamente.
    public bool limitarDuracion = true;
    public float segundosMaximosPartida = 420f; // se sobrescribe en el Inspector (600 en v9)

    [Header("Pruebas")]
    public KeyCode teclaReinicio = KeyCode.R; // Para disparar el reinicio a mano y comprobarlo

    private int episodios = 0; // Partidas jugadas en esta área
    private float tiempoPartida = 0f;

    // ---- Resultado de la partida ----
    // Se mantiene anotado hasta el reinicio, para que los agentes lo lean al
    // calcular su recompensa final y sus estadísticas.
    public bool ResultadoPendiente { get; private set; }
    public int Ganador { get; private set; } = -1;          // -1 = empate (o sin resolver)
    public int EquipoDerrotado { get; private set; } = -1;  // último eliminado (compatibilidad)

    // Bandos eliminados en esta partida, en orden de caída
    public struct Eliminacion
    {
        public int equipo;
        public float tiempo;
        public string motivo; // "castillo" o "ruina"
    }
    private readonly List<Eliminacion> eliminados = new List<Eliminacion>();
    public IReadOnlyList<Eliminacion> Eliminados() { return eliminados; }

    public bool EstaEliminado(int equipo)
    {
        foreach (Eliminacion e in eliminados) if (e.equipo == equipo) return true;
        return false;
    }

    // TRUE mientras se está reiniciando. Las tropas destruidas durante el reinicio
    // NO deben descontar población, porque las bases ya la han restaurado a su valor
    // inicial (Destroy() de Unity se resuelve al final del frame, no al instante).
    public bool EstaReiniciando { get; private set; }

    // Evita reiniciar dos veces en el mismo fotograma cuando varios agentes
    // piden a la vez un reinicio externo (el reset inicial de Python, p. ej.)
    private int fotogramaUltimoReinicio = -1;

    // Área (partida) que gestiona este objeto
    private AreaPartida miArea;
    public AreaPartida MiArea()
    {
        if (miArea == null) miArea = AreaPartida.Resolver(this);
        return miArea;
    }

    // ¿Hay agentes de aprendizaje gobernando esta partida?
    bool HayAgentes()
    {
        AreaPartida area = MiArea();
        return area != null && area.Agentes().Count > 0;
    }

    void Awake()
    {
        // Ya NO es un singleton único: hay un gestor por partida. 'Instancia'
        // se mantiene apuntando al del área visible, por comodidad del código
        // de interfaz y de las herramientas de depuración.
        AreaPartida area = MiArea();
        if (Instancia == null || (area != null && area.esAreaVisible)) Instancia = this;

        // Si no nos han asignado contenedor, usamos el del área (y si el área
        // tampoco tiene, ella acabará heredando el nuestro: siempre uno común).
        if (contenedorDinamico == null && area != null) contenedorDinamico = area.contenedorDinamico;

        // Si juega una persona, al terminar se muestra el cartel de victoria o
        // derrota en lugar de reiniciar la partida en el acto
        if (ConfigArena.HayJugador) modoEntrenamiento = false;
    }

    void Update()
    {
        // Atajo de desarrollo: pulsar R reinicia la partida del área visible
        if (Input.GetKeyDown(teclaReinicio) && MiArea() != null && MiArea().esAreaVisible)
        {
            ReiniciarPartida();
            // Los agentes rehacen su punto de partida (sin cerrar su episodio)
            foreach (AgenteRTS a in MiArea().Agentes()) a.EmpezarPartida();
        }

        VigilarDuracion();
    }

    // Si la partida se eterniza (nadie ataca, ambos atascados), se corta en empate.
    void VigilarDuracion()
    {
        if (!limitarDuracion || ResultadoPendiente) return;
        if (Time.timeScale == 0f) return; // partida ya terminada y pausada

        tiempoPartida += Time.deltaTime;

        if (tiempoPartida >= segundosMaximosPartida)
        {
            Debug.LogWarning($"GestorPartida: tiempo agotado ({segundosMaximosPartida}s). EMPATE.");
            Resolver(-1);
        }
    }

    // ========================================================================
    // ELIMINACIÓN Y FINAL
    // ========================================================================

    // Lo llama la base al caer. Se mantiene el nombre de siempre.
    public void TerminarPartida(int equipoDerrotado)
    {
        EliminarEquipo(equipoDerrotado, "castillo");
    }

    // Un bando queda fuera de la partida (castillo caído o ruina)
    public void EliminarEquipo(int equipo, string motivo)
    {
        if (ResultadoPendiente || EstaEliminado(equipo)) return;

        AreaPartida area = MiArea();
        BaseMilitar baseEquipo = (area != null) ? area.BaseDeEquipo(equipo) : null;
        if (baseEquipo != null) baseEquipo.Eliminada = true;

        eliminados.Add(new Eliminacion { equipo = equipo, tiempo = tiempoPartida, motivo = motivo });
        EquipoDerrotado = equipo;

        string prefijo = (area != null) ? $"[A{area.idArea}] " : "";
        Debug.Log($"{prefijo}ARENA eliminado equipo {equipo} ({ConfigArena.Etiqueta(equipo)}) por {motivo} a los {tiempoPartida:F1}s");

        // ¿Cuántos bandos siguen en pie?
        List<BaseMilitar> vivas = (area != null) ? area.BasesVivas() : new List<BaseMilitar>();
        if (vivas.Count <= 1)
        {
            Resolver(vivas.Count == 1 ? vivas[0].equipo : -1);
            return;
        }

        // Todos contra todos: la partida sigue sin el eliminado
        RetirarEquipo(equipo);
    }

    // Quita del mapa las tropas y edificios de un bando eliminado y para su IA
    void RetirarEquipo(int equipo)
    {
        AreaPartida area = MiArea();
        if (area == null) return;

        foreach (Tropa t in area.TropasDeEquipo(equipo))
            if (t != null) Destroy(t.gameObject);

        foreach (EdificioReclutamiento e in new List<EdificioReclutamiento>(area.Edificios()))
            if (e != null && e.equipo == equipo) Destroy(e.gameObject);

        BaseMilitar b = area.BaseDeEquipo(equipo);
        if (b != null)
        {
            IAEnemiga ia = b.GetComponent<IAEnemiga>();
            if (ia != null && ia.enabled) ia.Detener();
        }
    }

    // Cierra la partida: ganador = equipo superviviente, o -1 si es empate
    void Resolver(int ganador)
    {
        if (ResultadoPendiente) return;

        ResultadoPendiente = true;
        Ganador = ganador;
        if (ganador < 0) EquipoDerrotado = -1;

        RegistrarResultado();

        // --- Con agentes: cada uno cobra su final y se reinicia UNA vez ---
        if (HayAgentes())
        {
            FinalizarConAgentes();
            return;
        }

        // --- Sin agentes: comportamiento de siempre ---
        AreaPartida area = MiArea();
        if (modoEntrenamiento || area == null || !area.esAreaVisible)
        {
            ReiniciarPartida();
            return;
        }

        GameManager gm = FindObjectOfType<GameManager>();
        if (gm == null) return;
        if (ganador < 0) gm.TerminarPartidaPorTiempo();
        else gm.TerminarPartida(ganador == 0 ? 1 : 0); // el cartel es desde el punto de vista del azul
    }

    void FinalizarConAgentes()
    {
        List<AgenteRTS> agentes = MiArea().Agentes();

        // 1. Todos ven el final con el resultado anotado
        foreach (AgenteRTS a in agentes) a.CerrarPartida();

        // 2. Un único reinicio del área
        ReiniciarPartida();

        // 3. Todos empiezan la partida nueva desde el mismo estado
        foreach (AgenteRTS a in agentes) a.EmpezarPartida();
    }

    // Reinicio pedido desde fuera (tecla R, o ML-Agents al reiniciar el
    // entorno). Si varios agentes lo piden en el mismo fotograma, se hace uno.
    public void SolicitarReinicio()
    {
        if (fotogramaUltimoReinicio == Time.frameCount) return;
        ReiniciarPartida();
    }

    // ========================================================================
    // REGISTRO DE RESULTADOS (para la tabla del torneo)
    // ========================================================================
    void RegistrarResultado()
    {
        AreaPartida area = MiArea();
        int idArea = (area != null) ? area.idArea : -1;

        string eliminacion = "";
        foreach (Eliminacion e in eliminados)
            eliminacion += $"{e.equipo}@{e.tiempo.ToString("F1", CultureInfo.InvariantCulture)}:{e.motivo};";

        string saludes = "";
        if (area != null)
        {
            foreach (BaseMilitar b in area.Bases())
                saludes += $"{b.equipo}:{Mathf.RoundToInt(b.salud)};";
        }

        string etiquetaGanador = Ganador >= 0 ? ConfigArena.Etiqueta(Ganador) : "EMPATE";
        string duracion = tiempoPartida.ToString("F1", CultureInfo.InvariantCulture);

        Debug.Log($"[A{idArea}] ARENA | partida {episodios + 1} | bandos {ConfigArena.TextoBandos()} | " +
                  $"etiquetas {ConfigArena.TextoEtiquetas()} | ganador {Ganador} ({etiquetaGanador}) | " +
                  $"eliminados {eliminacion} | salud {saludes} | duracion {duracion}");

        string ruta = ConfigArena.SalidaCsv;
        if (string.IsNullOrEmpty(ruta)) return;

        try
        {
            bool nuevo = !System.IO.File.Exists(ruta);
            using (var w = new System.IO.StreamWriter(ruta, true, System.Text.Encoding.UTF8))
            {
                if (nuevo) w.WriteLine("fecha;area;partida;bandos;etiquetas;ganador;ganador_etiqueta;eliminados;salud;duracion");
                w.WriteLine(string.Join(";", new string[]
                {
                    System.DateTime.Now.ToString("s"),
                    idArea.ToString(),
                    (episodios + 1).ToString(),
                    ConfigArena.TextoBandos(),
                    ConfigArena.TextoEtiquetas(),
                    Ganador.ToString(),
                    etiquetaGanador,
                    eliminacion.Replace(';', '|'),
                    saludes.Replace(';', '|'),
                    duracion
                }));
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"GestorPartida: no puedo escribir el CSV de resultados ({ruta}): {ex.Message}");
        }
    }

    // ========================================================================
    // REINICIO
    // ========================================================================

    // Segundos transcurridos en la partida actual (lo usa el entorno de RL)
    public float TiempoPartida()
    {
        return tiempoPartida;
    }

    // Marca el resultado como ya recogido
    public void ConsumirResultado()
    {
        ResultadoPendiente = false;
        Ganador = -1;
        EquipoDerrotado = -1;
        eliminados.Clear();
    }

    public void ReiniciarPartida()
    {
        episodios++;
        fotogramaUltimoReinicio = Time.frameCount;
        Debug.Log($"GestorPartida: reiniciando partida (episodio {episodios})...");

        EstaReiniciando = true;
        tiempoPartida = 0f;
        ConsumirResultado();

        // Si veníamos de un fin de partida pausado, reanudamos el tiempo
        if (Time.timeScale == 0f) Time.timeScale = 1f;

        // El cartel de fin de partida solo existe para el área visible
        if (MiArea() != null && MiArea().esAreaVisible)
        {
            GameManager gm = FindObjectOfType<GameManager>();
            if (gm != null) gm.PrepararNuevaPartida();
        }

        if (regenerarMapaCadaEpisodio)
        {
            // TODO (futuro): destruir el mapa entero + bases y volver a generarlo con GeneradorTablero.
            Debug.LogWarning("GestorPartida: la regeneración de mapa aún no está implementada. Uso mapa fijo.");
        }

        // 1. Vaciar el contenedor dinámico. Pedimos el del ÁREA para asegurarnos
        //    de vaciar exactamente el mismo sitio donde nacen las tropas.
        Transform contenedor = (MiArea() != null) ? MiArea().Contenedor() : contenedorDinamico;

        if (contenedor != null)
        {
            for (int i = contenedor.childCount - 1; i >= 0; i--)
            {
                Destroy(contenedor.GetChild(i).gameObject);
            }
        }
        else
        {
            Debug.LogWarning("GestorPartida: no encuentro contenedor dinámico que vaciar.");
        }

        // A partir de aquí SOLO tocamos objetos de NUESTRA partida: con varias
        // áreas entrenando a la vez, reiniciar todo cortaría los episodios ajenos.
        AreaPartida area = MiArea();

        // 2. Restaurar el estado de cada base (vida, recursos, población, nivel)
        foreach (BaseMilitar b in area.Bases())
        {
            b.ReiniciarEstado();
        }

        // 2.5. Reabastecer los nodos de recurso (árboles, minas) a su estado lleno
        foreach (Recurso r in area.Recursos())
        {
            r.ReiniciarRecurso();
        }

        // 3. Volver a crear la tropa inicial (el Leñador gratis) de cada base
        foreach (BaseMilitar b in area.Bases())
        {
            b.SpawnTropaInicial();
        }

        // 4. Reiniciar el cerebro de cada IA enemiga de esta partida
        foreach (BaseMilitar b in area.Bases())
        {
            IAEnemiga c = b.GetComponent<IAEnemiga>();
            if (c != null && c.enabled) c.ReiniciarComandante();
        }

        // Las destrucciones pendientes se resuelven al final del frame; hasta entonces
        // mantenemos la bandera para que no descuenten población de la partida nueva.
        StartCoroutine(TerminarReinicio());
    }

    private System.Collections.IEnumerator TerminarReinicio()
    {
        yield return new WaitForEndOfFrame();
        EstaReiniciando = false;
    }
}
