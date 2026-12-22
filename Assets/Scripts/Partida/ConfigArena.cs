using UnityEngine;
using System.Globalization;

// ============================================================================
// CONFIGURACIÓN DE LA ARENA (qué bandos hay y quién controla cada uno)
//
// Una partida ya no es siempre "agente (azul) contra IA (roja)". Puede haber de
// 2 a 4 bandos, y cada uno lo controla un agente de aprendizaje o la IA
// programada. La configuración llega por la línea de comandos del ejecutable,
// que es como la pasan mlagents-learn (--env-args) y el árbitro en Python
// (arena.py). Todos los argumentos son opcionales:
//
//   -bandos agente,ia            Un controlador por bando, en orden de equipo.
//                                Valores: agente | ia | jugador. Entre 2 y 4 bandos.
//                                "jugador" (solo en el bando 0, el azul) es para jugar
//                                tú: ni agente ni IA, y solo se juega el área visible.
//   -etiquetas PPO_s1,IA         Nombre de cada jugador, solo para el registro.
//   -salidaArena ruta.csv        Archivo donde se añade una línea por partida.
//   -recompensaEmpate 0          Recompensa de un empate por tiempo. Si no se
//                                indica, el empate vale lo mismo que la derrota,
//                                igual que en los entrenamientos v9.
//
// Sin argumentos se usa la configuración de siempre ("agente,ia"), así que los
// entrenamientos y scripts anteriores siguen funcionando exactamente igual.
// En el editor se pueden fijar los mismos valores con ConfiguracionArena.
// ============================================================================

public enum ControlBando { Agente, IA, Jugador }

public static class ConfigArena
{
    public const int MAX_BANDOS = 4;

    static bool cargada = false;
    static ControlBando[] bandos = { ControlBando.Agente, ControlBando.IA };
    static string[] etiquetas = null;
    static string salidaCsv = null;
    static bool hayRecompensaEmpate = false;
    static float recompensaEmpate = 0f;

    // ¿Se ha indicado alguna configuración (argumentos o editor)?
    // Ojo: la consulta también debe disparar la lectura de los argumentos; si
    // no, el primero en preguntar (AreaPartida, al despertar) veía "false".
    static bool personalizada = false;
    public static bool Personalizada { get { Cargar(); return personalizada; } }

    // ------------------------------------------------------------------
    // Lectura perezosa: se carga la primera vez que alguien pregunta, da
    // igual en qué orden se despierten los scripts.
    // ------------------------------------------------------------------
    static void Cargar()
    {
        if (cargada) return;
        cargada = true;

        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string siguiente = (i + 1 < args.Length) ? args[i + 1] : null;
            switch (args[i])
            {
                case "-bandos":
                    if (siguiente != null) { FijarBandos(siguiente); personalizada = true; }
                    break;
                case "-etiquetas":
                    if (siguiente != null) { etiquetas = siguiente.Split(','); personalizada = true; }
                    break;
                case "-salidaArena":
                    if (siguiente != null) { salidaCsv = siguiente; personalizada = true; }
                    break;
                case "-recompensaEmpate":
                    if (siguiente != null && float.TryParse(siguiente, NumberStyles.Float, CultureInfo.InvariantCulture, out float r))
                    {
                        hayRecompensaEmpate = true;
                        recompensaEmpate = r;
                        personalizada = true;
                    }
                    break;
            }
        }

        if (personalizada) Debug.Log("ARENA config: " + Resumen());
    }

    static void FijarBandos(string texto)
    {
        string[] partes = texto.Split(',');
        int n = Mathf.Clamp(partes.Length, 2, MAX_BANDOS);
        ControlBando[] nuevos = new ControlBando[n];

        for (int i = 0; i < n; i++)
        {
            string p = (i < partes.Length) ? partes[i].Trim().ToLowerInvariant() : "ia";
            if (p == "agente" || p == "a")
            {
                nuevos[i] = ControlBando.Agente;
            }
            else if (p == "jugador" || p == "j" || p == "humano")
            {
                // La interfaz y la selección de tropas solo manejan el bando 0
                if (i == 0) nuevos[i] = ControlBando.Jugador;
                else
                {
                    Debug.LogWarning($"ARENA: 'jugador' solo puede ser el primer bando (azul); el bando {i} lo controlará la IA.");
                    nuevos[i] = ControlBando.IA;
                }
            }
            else
            {
                nuevos[i] = ControlBando.IA;
            }
        }
        bandos = nuevos;
    }

    // ------------------------------------------------------------------
    // Fijada desde el editor (ConfiguracionArena). Solo antes de empezar.
    // ------------------------------------------------------------------
    public static void FijarDesdeEditor(string textoBandos, string textoEtiquetas, string rutaCsv,
                                        bool usarRecompensaEmpate, float valorEmpate)
    {
        Cargar(); // por si hubiera argumentos: el editor los sustituye
        if (!string.IsNullOrEmpty(textoBandos)) FijarBandos(textoBandos);
        etiquetas = string.IsNullOrEmpty(textoEtiquetas) ? null : textoEtiquetas.Split(',');
        salidaCsv = string.IsNullOrEmpty(rutaCsv) ? null : rutaCsv;
        hayRecompensaEmpate = usarRecompensaEmpate;
        recompensaEmpate = valorEmpate;
        personalizada = true;
        Debug.Log("ARENA config (editor): " + Resumen());
    }

    // ------------------------------------------------------------------
    // CONSULTAS
    // ------------------------------------------------------------------
    public static int NumeroBandos { get { Cargar(); return bandos.Length; } }

    public static ControlBando Control(int equipo)
    {
        Cargar();
        if (equipo < 0 || equipo >= bandos.Length) return ControlBando.IA;
        return bandos[equipo];
    }

    public static bool EsAgente(int equipo) { return Control(equipo) == ControlBando.Agente; }

    public static bool EsJugador(int equipo) { return Control(equipo) == ControlBando.Jugador; }

    // ¿Juega una persona? Entonces solo se usa el área visible y no hay reinicio automático.
    public static bool HayJugador { get { return EsJugador(0); } }

    public static int NumeroAgentes
    {
        get
        {
            Cargar();
            int n = 0;
            foreach (ControlBando b in bandos) if (b == ControlBando.Agente) n++;
            return n;
        }
    }

    public static string Etiqueta(int equipo)
    {
        Cargar();
        if (etiquetas != null && equipo >= 0 && equipo < etiquetas.Length && etiquetas[equipo].Trim() != "")
            return etiquetas[equipo].Trim();
        switch (Control(equipo))
        {
            case ControlBando.Agente:  return $"agente{equipo}";
            case ControlBando.Jugador: return "Jugador";
            default:                   return $"IA{equipo}";
        }
    }

    public static string SalidaCsv { get { Cargar(); return salidaCsv; } }

    // Devuelve true y el valor si se ha fijado una recompensa de empate propia
    public static bool RecompensaEmpate(out float valor)
    {
        Cargar();
        valor = recompensaEmpate;
        return hayRecompensaEmpate;
    }

    public static string TextoBandos()
    {
        Cargar();
        string[] t = new string[bandos.Length];
        for (int i = 0; i < bandos.Length; i++)
            t[i] = bandos[i] == ControlBando.Agente ? "agente" : bandos[i] == ControlBando.Jugador ? "jugador" : "ia";
        return string.Join(",", t);
    }

    public static string TextoEtiquetas()
    {
        int n = NumeroBandos;
        string[] t = new string[n];
        for (int i = 0; i < n; i++) t[i] = Etiqueta(i);
        return string.Join(",", t);
    }

    public static string Resumen()
    {
        string empate = hayRecompensaEmpate ? recompensaEmpate.ToString(CultureInfo.InvariantCulture) : "= derrota";
        return $"bandos {TextoBandos()} | etiquetas {TextoEtiquetas()} | empate {empate} | csv {(salidaCsv ?? "-")}";
    }
}
