using UnityEngine;
using Unity.AI.Navigation;
using System.Collections.Generic;

public class GeneradorTablero : MonoBehaviour
{
    [Header("Semilla del Mapa")]
    // Con semilla fija, el mapa sale SIEMPRE igual. Imprescindible para experimentar:
    // si cada prueba genera un mapa distinto, parte de la diferencia entre dos
    // ejecuciones se debe a la disposición de árboles y minas, no al cambio probado.
    // Y para comparar PPO con DQN, ambos deben jugar exactamente en los mismos mapas.
    public bool usarSemillaFija = true;
    public int semilla = 12345;
    // Cada área suma su identificador a la semilla: las cuatro partidas tienen
    // mapas distintos entre sí (más variedad para aprender), pero siempre los mismos.
    public bool semillaDistintaPorArea = true;

    [Header("Dimensiones del Mapa")]
    public int anchoMapa = 50;
    public int altoMapa = 50;

    [Header("Bases y Zonas Seguras")]
    public int cantidadBases = 3; 
    public float distanciaMinimaBases = 15f; 
    public int radioDespejado = 3; 

    [Header("Generación Procedimental")]
    public float escalaRuido = 0.15f; 
    [Space(5)]
    public float escalaRuidoAgua = 0.08f; 
    [Range(0f, 1f)] public float umbralAgua = 0.25f; 
    [Space(5)]
    [Range(0f, 1f)] public float densidadArboles = 0.55f;
    [Range(0f, 1f)] public float densidadMontanas = 0.75f;
    [Range(0f, 1f)] public float probabilidadOro = 0.02f;
    [Range(0f, 1f)] public float probabilidadDecoracion = 0.05f; 

    [Header("Piezas Base (Suelos)")]
    public GameObject prefabAgua;
    public GameObject prefabHierba;

    [Header("Edificios y Recursos Únicos")]
    public GameObject prefabMina;
    // Con la arena, el prefab de cada castillo depende de QUIÉN lo controla, no
    // de su color: el azul trae las unidades que obedecen órdenes (las del
    // agente) y el rojo trae la IA programada y sus recolectores autónomos.
    // El color de cada bando se aplica después (ColorEquipo).
    public GameObject prefabBaseAzul;
    public GameObject prefabBaseRoja;

    [Header("Variedad de Naturaleza (Arrays)")]
    public GameObject[] prefabsMontañas; 
    public GameObject[] prefabsArboles; 
    public GameObject[] prefabsDecoraciones; 

    [Header("Ajustes Hexagonales")]
    public float distanciaX = 1.73f;
    public float distanciaZ = 1.5f;

    private List<Vector2Int> posicionesBases = new List<Vector2Int>();

    void Start()
    {
        // Aislamos el generador aleatorio: guardamos su estado, generamos con
        // nuestra semilla y lo devolvemos como estaba. Así la semilla del mapa no
        // altera el resto de decisiones aleatorias del juego (personalidad de la
        // IA, dispersión de tropas...).
        Random.State estadoPrevio = Random.state;
        if (usarSemillaFija)
        {
            int id = 0;
            AreaPartida area = AreaPartida.Resolver(this);
            if (semillaDistintaPorArea && area != null) id = area.idArea;
            Random.InitState(semilla + id * 1000);
        }

        float semillaX = Random.Range(0f, 10000f);
        float semillaZ = Random.Range(0f, 10000f);
        
        float semillaAguaX = Random.Range(0f, 10000f);
        float semillaAguaZ = Random.Range(0f, 10000f);

        CalcularPosicionesBases();
        GenerarNivelProcedimental(semillaX, semillaZ, semillaAguaX, semillaAguaZ);

        Random.state = estadoPrevio; // devolvemos el azar como estaba
        
        // Horneamos SOLO nuestra jerarquía. Si la superficie recogiera toda la
        // escena, cada área incluiría los mapas de las demás en su malla de
        // navegación y las tropas podrían caminar de una partida a otra.
        NavMeshSurface superficie = GetComponent<NavMeshSurface>();
        superficie.collectObjects = CollectObjects.Children;
        superficie.BuildNavMesh();
    }

    void CalcularPosicionesBases()
    {
        posicionesBases.Clear();
        int intentos = 0; 
        
        // Sin configuración de arena: las bases del Inspector (como siempre).
        // Con ella: una por bando. Con 2 bandos el mapa sale idéntico al de los
        // entrenamientos anteriores, porque el azar se consume en el mismo orden.
        int numeroBases = ConfigArena.Personalizada ? ConfigArena.NumeroBandos : cantidadBases;

        while (posicionesBases.Count < numeroBases && intentos < 1000)
        {
            int randX = Random.Range(6, anchoMapa - 6);
            int randZ = Random.Range(6, altoMapa - 6);
            Vector2Int nuevaPos = new Vector2Int(randX, randZ);

            bool muyCerca = false;
            foreach(Vector2Int posGuardada in posicionesBases)
            {
                if (Vector2.Distance(nuevaPos, posGuardada) < distanciaMinimaBases)
                {
                    muyCerca = true;
                    break;
                }
            }

            if (!muyCerca) posicionesBases.Add(nuevaPos);
            intentos++;
        }
    }

    bool EsZonaSegura(int x, int z, out bool esCentro, out int idBase)
    {
        esCentro = false;
        idBase = -1;

        for (int i = 0; i < posicionesBases.Count; i++)
        {
            float distancia = Vector2.Distance(new Vector2(x, z), new Vector2(posicionesBases[i].x, posicionesBases[i].y));
            if (distancia == 0) 
            {
                esCentro = true;
                idBase = i;
                return true;
            }
            if (distancia <= radioDespejado) return true; 
        }
        return false;
    }

    void GenerarNivelProcedimental(float seedX, float seedZ, float seedAguaX, float seedAguaZ)
    {
        int capaSuelo = LayerMask.NameToLayer("Suelo");

        for (int z = 0; z < altoMapa; z++)
        {
            for (int x = 0; x < anchoMapa; x++)
            {
                float desplazamientoX = (z % 2 == 0) ? 0f : (distanciaX / 2f);
                // Relativa a la posición del generador: así cada área construye su
                // mapa donde está colocada, en lugar de todas en el origen del mundo.
                Vector3 posicion = transform.position
                                 + new Vector3((x * distanciaX) + desplazamientoX, 0f, z * distanciaZ);

                int tipoSuelo = 1; 
                int adornoElegido = 0; 
                int equipoBase = -1;

                bool esCentroBase;
                int idBase;
                bool zonaProtegida = EsZonaSegura(x, z, out esCentroBase, out idBase);

                if (x == 0 || x == anchoMapa - 1 || z == 0 || z == altoMapa - 1)
                {
                    tipoSuelo = 0; 
                }
                else if (esCentroBase)
                {
                    adornoElegido = 4; // castillo
                    equipoBase = idBase; // la base i es la del equipo i
                }
                else if (zonaProtegida)
                {
                    if (Random.value < probabilidadDecoracion) adornoElegido = 7; 
                }
                else
                {
                    float ruidoAgua = Mathf.PerlinNoise((x + seedAguaX) * escalaRuidoAgua, (z + seedAguaZ) * escalaRuidoAgua);
                    if (ruidoAgua < umbralAgua)
                    {
                        tipoSuelo = 0; 
                    }
                    else
                    {
                        float ruidoNaturaleza = Mathf.PerlinNoise((x + seedX) * escalaRuido, (z + seedZ) * escalaRuido);
                        
                        if (ruidoNaturaleza > densidadMontanas) adornoElegido = 2;
                        else if (ruidoNaturaleza > densidadArboles) adornoElegido = 6;
                        else 
                        {
                            if (Random.value < probabilidadOro) adornoElegido = 3;
                            else if (Random.value < probabilidadDecoracion) adornoElegido = 7;
                        }
                    }
                }

                // 1. Instanciar suelo
                GameObject prefabCasilla = (tipoSuelo == 0) ? prefabAgua : prefabHierba;
                GameObject baldosa = Instantiate(prefabCasilla, posicion, prefabCasilla.transform.rotation, this.transform);

                baldosa.layer = capaSuelo;
                foreach (Transform hijo in baldosa.GetComponentsInChildren<Transform>(true))
                {
                    hijo.gameObject.layer = capaSuelo;
                }

                // 2. Elegir el adorno  
                GameObject prefabAdornoFinal = null;
                switch (adornoElegido)
                {
                    case 2: 
                        if (prefabsMontañas.Length > 0) 
                            prefabAdornoFinal = prefabsMontañas[Random.Range(0, prefabsMontañas.Length)];
                        break;
                    case 3: prefabAdornoFinal = prefabMina; break;
                    case 4: prefabAdornoFinal = PrefabBase(equipoBase); break;
                    case 6: 
                        if (prefabsArboles.Length > 0) 
                            prefabAdornoFinal = prefabsArboles[Random.Range(0, prefabsArboles.Length)];
                        break;
                    case 7:
                        if (prefabsDecoraciones.Length > 0) 
                            prefabAdornoFinal = prefabsDecoraciones[Random.Range(0, prefabsDecoraciones.Length)];
                        break;
                }

                // 3. Instanciar adorno COMO HIJO de la baldosa y llamar a la cámara
                if (prefabAdornoFinal != null)
                {
                    // AQUÍ ESTÁ EL CAMBIO CLAVE: baldosa.transform
                    GameObject adorno = Instantiate(prefabAdornoFinal, posicion, prefabAdornoFinal.transform.rotation, baldosa.transform);

                    if (adornoElegido == 4) PrepararBase(adorno, equipoBase);

                    if (adornoElegido == 4 && equipoBase == 0) 
                    {
                        // Solo el área que ve el jugador controla la cámara; las demás
                        // entrenan de fondo y no deben pelearse por ella.
                        AreaPartida area = AreaPartida.Resolver(this);
                        bool esVisible = (area == null) || area.esAreaVisible;
                        CamaraControlador camara = (esVisible && Camera.main != null)
                            ? Camera.main.GetComponent<CamaraControlador>() : null;
                        if (camara != null)
                        {
                            camara.CentrarEn(posicion);
                        }
                    }
                }
            }
        }
    }

    // Prefab del castillo del equipo k: el azul si lo controla un agente o el
    // jugador, el rojo (con su IA) si lo controla la IA programada. Sin configuración de
    // arena, como siempre: azul el 0 y rojo el resto.
    GameObject PrefabBase(int equipo)
    {
        if (!ConfigArena.Personalizada) return (equipo == 0) ? prefabBaseAzul : prefabBaseRoja;
        return ConfigArena.Control(equipo) == ControlBando.IA ? prefabBaseRoja : prefabBaseAzul;
    }

    // Asigna el equipo al castillo recién creado (antes de su Start, que es
    // cuando crea su leñador inicial) y le pone el color de su bando si el
    // prefab traía otro. La IA solo funciona en los bandos que controla.
    void PrepararBase(GameObject objeto, int equipo)
    {
        BaseMilitar castillo = objeto.GetComponentInChildren<BaseMilitar>(true);
        if (castillo == null) return;

        if (castillo.equipo != equipo)
        {
            castillo.equipo = equipo;
            ColorEquipo.Aplicar(objeto, equipo);
        }

        if (ConfigArena.Personalizada)
        {
            IAEnemiga ia = objeto.GetComponentInChildren<IAEnemiga>(true);
            if (ia != null) ia.enabled = ConfigArena.Control(equipo) == ControlBando.IA;
        }
    }
}
