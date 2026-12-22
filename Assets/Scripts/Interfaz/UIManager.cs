using UnityEngine;
using System.Collections.Generic;
using UnityEngine.UI;
using TMPro;
using UnityEngine.EventSystems;

public class UIManager : MonoBehaviour
{
    public static UIManager Instancia;

    [Header("Panel Económico")]
    public TextMeshProUGUI txtNivelCastillo;
    public TextMeshProUGUI txtPoblacion;
    public TextMeshProUGUI txtMadera;
    public TextMeshProUGUI txtPiedra;
    public TextMeshProUGUI txtOro;

    [Header("Coste de Mejora del Castillo")]
    public TextMeshProUGUI txtCosteMejora; // Muestra lo que cuesta subir al siguiente nivel
    public Button botonMejorarCastillo;    // Se desactiva si no llegan los recursos

    [Header("Panel de Selección")]
    public GameObject panelSeleccion;
    public TextMeshProUGUI txtNombreUnidad;
    public TextMeshProUGUI txtVidaUnidad;
    public TextMeshProUGUI txtAtaqueUnidad;
    public Image imgRetratoUnidad;
    public Image barraVidaUnidad; // Relleno de la barra de vida (lo crea el tema medieval)
    public Button botonLicenciar; // Retira la unidad seleccionada y devuelve parte del coste

    [Header("Menús")]
    public GameObject panelReclutamiento;

    [Header("Botones de Reclutamiento (Castillo)")]
    // El castillo solo produce Leñador y Caballero.
    public Button botonLeñador;
    public Button botonCaballero;

    [Header("Nuevos Paneles y Construcción")]
    public GameObject panelConstruccion;
    public SistemaConstruccion sistemaConstruccion;

    [Header("Prefabs de Edificios")]
    public GameObject hologramaCampamentoMinero;
    public GameObject prefabCampamentoMineroReal;
    public GameObject hologramaGaleriaTiro;
    public GameObject prefabGaleriaTiroReal;
    public GameObject hologramaGremioComercial;
    public GameObject prefabGremioComercialReal;
    public GameObject hologramaColiseo;
    public GameObject prefabColiseoReal;

    [Header("Límites de Construcción")]
    public int limiteEdificios = 3;
    [Space(5)]
    public Button botonConstruirCampamento;
    public TextMeshProUGUI textoLimiteCampamento;
    [Space(5)]
    public Button botonConstruirGaleria;
    public TextMeshProUGUI textoLimiteGaleria;
    [Space(5)]
    public Button botonConstruirGremio;
    public TextMeshProUGUI textoLimiteGremio;
    [Space(5)]
    public Button botonConstruirColiseo;
    public TextMeshProUGUI textoLimiteColiseo;

    [Header("Menús de Edificios Seleccionados")]
    public GameObject panelCampamentoMinero;
    public GameObject panelGaleriaTiro;
    public GameObject panelGremioComercial;
    public GameObject panelColiseo;
    private EdificioReclutamiento edificioSeleccionado;

    private Tropa tropaSeleccionada;

    // Paleta del tema medieval (piedra y hierro): texto crema sobre piedra oscura
    private static readonly Color colorTexto = new Color(0.91f, 0.84f, 0.67f);
    private static readonly Color colorAviso = new Color(0.95f, 0.55f, 0.45f);  // falta algo
    private static readonly Color colorApagado = new Color(0.62f, 0.62f, 0.64f); // no disponible

    // Guardamos aquí el castillo del jugador para no buscarlo en cada clic de botón.
    private BaseMilitar baseJugador;

    void Awake()
    {
        if (Instancia == null) Instancia = this;
        else Destroy(gameObject);
    }

    void Start()
    {
        OcultarPanelSeleccion();
    }

    void Update()
    {
        if (panelSeleccion.activeSelf)
        {
            if (tropaSeleccionada != null)
            {
                txtVidaUnidad.text = (int)tropaSeleccionada.salud + " / " + (int)tropaSeleccionada.saludMaxima;
                if (barraVidaUnidad != null && tropaSeleccionada.saludMaxima > 0)
                    barraVidaUnidad.fillAmount = Mathf.Clamp01(tropaSeleccionada.salud / tropaSeleccionada.saludMaxima);
            }
            else
            {
                OcultarPanelSeleccion();
            }
        }
    }

    // --- Buscador cacheado de la base del jugador (Equipo 0) ---
    private BaseMilitar ObtenerBaseJugador()
    {
        if (baseJugador == null)
        {
            // La interfaz siempre representa al ÁREA VISIBLE
            AreaPartida area = AreaPartida.AreaVisible();
            if (area != null) baseJugador = area.BaseDeEquipo(0);
        }
        return baseJugador;
    }

    public void ActualizarEconomia(int nivel, int popActual, int popMax, int madera, int piedra, int oro)
    {
        txtNivelCastillo.text = "Castillo · Nivel " + nivel;
        txtPoblacion.text = "Población: " + popActual + " / " + popMax;
        txtMadera.text = "Madera: " + madera;
        txtPiedra.text = "Piedra: " + piedra;
        txtOro.text = "Oro: " + oro;

        ActualizarCosteMejora();
        RefrescarPanelConstruccion();
        RefrescarBotonesReclutamiento();
    }

    // Muestra cuánto cuesta el siguiente nivel y marca en rojo lo que falta
    private void ActualizarCosteMejora()
    {
        BaseMilitar castillo = ObtenerBaseJugador();
        if (castillo == null) return;

        bool esMaximo = castillo.nivelCastillo >= castillo.nivelMaximo;

        if (txtCosteMejora != null)
        {
            if (esMaximo)
            {
                txtCosteMejora.text = "Nivel máximo";
                txtCosteMejora.color = colorTexto;
            }
            else
            {
                int m, p, o;
                castillo.CosteSiguienteNivel(out m, out p, out o);

                // Solo mostramos los recursos que de verdad hacen falta
                txtCosteMejora.text = "Mejora: " + TextoCoste(m, p, o);
                txtCosteMejora.color = castillo.PuedeMejorar() ? colorTexto : colorAviso;
            }
        }

        if (botonMejorarCastillo != null)
        {
            botonMejorarCastillo.interactable = !esMaximo && castillo.PuedeMejorar();
        }
    }

    public void MostrarInfoTropa(Tropa tropa, int ataque)
    {
        tropaSeleccionada = tropa;
        panelSeleccion.SetActive(true);
        txtNombreUnidad.text = NombreVisible(tropa.tipo);

        // Los recolectores no combaten: en lugar de "Daño: 0" se indica qué recogen
        txtAtaqueUnidad.text = tropa.EsRecolector()
            ? "Recolecta: " + RecursoQueRecolecta(tropa.tipo)
            : "Daño: " + ataque;

        if (imgRetratoUnidad != null)
        {
            // Sin retrato, la imagen se oculta. Antes se quedaba el de la última
            // unidad seleccionada (un leñador aparecía con la cara del caballero).
            bool hayRetrato = tropa.retratoTropa != null;
            imgRetratoUnidad.sprite = tropa.retratoTropa;
            imgRetratoUnidad.color = hayRetrato ? Color.white : new Color(1f, 1f, 1f, 0f);
        }
    }

    // Nombre para la ficha. Se deduce del tipo, no del nombre del objeto,
    // que arrastra "(Clone)" y los sufijos de los prefabs.
    static string NombreVisible(TipoTropa tipo)
    {
        switch (tipo)
        {
            case TipoTropa.Lenador:   return "Leñador";
            case TipoTropa.Minero:    return "Minero";
            case TipoTropa.Tesorero:  return "Recolector de oro";
            case TipoTropa.Caballero: return "Caballero";
            case TipoTropa.Arquero:   return "Arquero";
            case TipoTropa.Gladiador: return "Gladiador";
            default:                  return tipo.ToString();
        }
    }

    static string RecursoQueRecolecta(TipoTropa tipo)
    {
        switch (tipo)
        {
            case TipoTropa.Lenador: return "madera";
            case TipoTropa.Minero:  return "piedra";
            default:                return "oro";
        }
    }

    // Retira la unidad seleccionada a cambio de parte de sus recursos
    public void BotonLicenciarTropa()
    {
        if (tropaSeleccionada == null) return;

        BaseMilitar castillo = ObtenerBaseJugador();
        if (castillo == null) return;

        castillo.LicenciarTropa(tropaSeleccionada);
        OcultarPanelSeleccion();
    }

    public void OcultarPanelSeleccion()
    {
        tropaSeleccionada = null;
        panelSeleccion.SetActive(false);
    }

    // --- BOTONES DEL CASTILLO ---
    public void BotonMejorarCastillo()
    {
        BaseMilitar b = ObtenerBaseJugador();
        if (b != null) b.MejorarCastillo();
    }

    public void BotonComprarLeñador()
    {
        BaseMilitar b = ObtenerBaseJugador();
        if (b != null) b.ComprarLeñador();
    }

    public void BotonComprarCaballero()
    {
        BaseMilitar b = ObtenerBaseJugador();
        if (b != null) b.ComprarCaballero();
    }

    public void AbrirPanelConstruccion()
    {
        if (panelReclutamiento != null) panelReclutamiento.SetActive(false);
        if (panelConstruccion != null) panelConstruccion.SetActive(true);
        RefrescarPanelConstruccion();
    }

    // Recalcula límite, nivel y recursos de los cuatro edificios. Se llama al
    // abrir el panel y cada vez que cambia la economía: antes solo se evaluaba
    // al abrirlo y los botones se quedaban desfasados.
    void RefrescarPanelConstruccion()
    {
        if (panelConstruccion == null || !panelConstruccion.activeSelf) return;

        int contCampamentos = 0, contGalerias = 0, contGremios = 0, contColiseos = 0;

        // Contamos solo los edificios DEL JUGADOR y del área visible
        AreaPartida areaUI = AreaPartida.AreaVisible();
        if (areaUI == null) return;

        foreach (EdificioReclutamiento edificio in areaUI.Edificios())
        {
            if (edificio.equipo != 0) continue;

            if (edificio.nombreEdificio == "Campamento Minero") contCampamentos++;
            else if (edificio.nombreEdificio == "Galeria de Tiro") contGalerias++;
            else if (edificio.nombreEdificio == "Gremio Comercial") contGremios++;
            else if (edificio.nombreEdificio == "Coliseo") contColiseos++;
        }

        ConfigurarBotonConstruccion(botonConstruirCampamento, textoLimiteCampamento, "Campamento", contCampamentos, prefabCampamentoMineroReal);
        ConfigurarBotonConstruccion(botonConstruirGaleria, textoLimiteGaleria, "Arquería", contGalerias, prefabGaleriaTiroReal);
        ConfigurarBotonConstruccion(botonConstruirGremio, textoLimiteGremio, "Gremio", contGremios, prefabGremioComercialReal);
        ConfigurarBotonConstruccion(botonConstruirColiseo, textoLimiteColiseo, "Coliseo", contColiseos, prefabColiseoReal);
    }

    private void ConfigurarBotonConstruccion(Button boton, TextMeshProUGUI texto, string nombre, int cantidad, GameObject prefabReal)
    {
        if (boton == null || texto == null) return;

        EdificioReclutamiento datos = EdificioReclutamiento.DatosDePrefab(prefabReal);
        BaseMilitar castillo = ObtenerBaseJugador();

        // Sin datos o sin castillo no podemos evaluar nada
        if (datos == null || castillo == null)
        {
            texto.text = $"{nombre} (?)";
            texto.color = colorApagado;
            boton.interactable = false;
            return;
        }

        bool limiteOk = cantidad < limiteEdificios;
        bool nivelOk = castillo.nivelCastillo >= datos.nivelRequerido;
        bool recursosOk = castillo.madera >= datos.costeConstruccionMadera
                       && castillo.piedra >= datos.costeConstruccionPiedra
                       && castillo.oro >= datos.costeConstruccionOro;

        // El texto explica por qué no se puede, que es lo útil para el jugador
        if (!nivelOk)
        {
            texto.text = $"Requiere castillo nivel {datos.nivelRequerido}";
            texto.color = colorAviso;
        }
        else if (!limiteOk)
        {
            texto.text = $"Límite alcanzado ({cantidad}/{limiteEdificios})";
            texto.color = colorApagado;
        }
        else
        {
            texto.text = $"{cantidad}/{limiteEdificios}  ·  " + TextoCoste(datos.costeConstruccionMadera, datos.costeConstruccionPiedra, datos.costeConstruccionOro);
            texto.color = recursosOk ? colorTexto : colorAviso;
        }

        boton.interactable = limiteOk && nivelOk && recursosOk;
    }

    public void CerrarPanelConstruccion()
    {
        if (panelConstruccion != null) panelConstruccion.SetActive(false);
        if (panelReclutamiento != null) panelReclutamiento.SetActive(true);
    }

    // --- CONSTRUCCIÓN (el panel solo se cierra si de verdad se pudo empezar) ---
    public void BotonConstruirCampamentoMinero()
    {
        if (sistemaConstruccion.EmpezarConstruccion(hologramaCampamentoMinero, prefabCampamentoMineroReal))
            CerrarPanelConstruccion();
    }

    public void BotonConstruirGaleriaDeTiro()
    {
        if (sistemaConstruccion.EmpezarConstruccion(hologramaGaleriaTiro, prefabGaleriaTiroReal))
            CerrarPanelConstruccion();
    }

    public void BotonConstruirGremioComercial()
    {
        if (sistemaConstruccion.EmpezarConstruccion(hologramaGremioComercial, prefabGremioComercialReal))
            CerrarPanelConstruccion();
    }

    public void BotonConstruirColiseo()
    {
        if (sistemaConstruccion.EmpezarConstruccion(hologramaColiseo, prefabColiseoReal))
            CerrarPanelConstruccion();
    }

    // Cierra TODOS los menús de golpe (castillo, construcción y edificios).
    // Lo llama Movimiento al hacer clic fuera, para que nunca se solapen paneles.
    public void CerrarTodosLosPaneles()
    {
        if (panelReclutamiento != null) panelReclutamiento.SetActive(false);
        if (panelConstruccion != null) panelConstruccion.SetActive(false);
        CerrarMenuEdificio();
    }

    // --- INTERFAZ CONTEXTUAL DE EDIFICIOS SELECCIONADOS ---
    public void AbrirMenuEdificio(EdificioReclutamiento edificio)
    {
        if (panelReclutamiento != null) panelReclutamiento.SetActive(false);
        if (panelConstruccion != null) panelConstruccion.SetActive(false);

        if (panelCampamentoMinero != null) panelCampamentoMinero.SetActive(false);
        if (panelGaleriaTiro != null) panelGaleriaTiro.SetActive(false);
        if (panelGremioComercial != null) panelGremioComercial.SetActive(false);
        if (panelColiseo != null) panelColiseo.SetActive(false);

        edificioSeleccionado = edificio;

        if (edificio.nombreEdificio == "Campamento Minero") { if (panelCampamentoMinero != null) panelCampamentoMinero.SetActive(true); }
        else if (edificio.nombreEdificio == "Galeria de Tiro") { if (panelGaleriaTiro != null) panelGaleriaTiro.SetActive(true); }
        else if (edificio.nombreEdificio == "Gremio Comercial") { if (panelGremioComercial != null) panelGremioComercial.SetActive(true); }
        else if (edificio.nombreEdificio == "Coliseo") { if (panelColiseo != null) panelColiseo.SetActive(true); }

        RefrescarBotonesReclutamiento();
    }

    public void BotonReclutarTropaEnEdificio()
    {
        if (edificioSeleccionado != null)
        {
            edificioSeleccionado.ComprarTropa();
        }
    }

    public void CerrarMenuEdificio()
    {
        if (panelCampamentoMinero != null) panelCampamentoMinero.SetActive(false);
        if (panelGaleriaTiro != null) panelGaleriaTiro.SetActive(false);
        if (panelGremioComercial != null) panelGremioComercial.SetActive(false);
        if (panelColiseo != null) panelColiseo.SetActive(false);

        edificioSeleccionado = null;
    }

    public void MostrarPanelReclutamiento(bool mostrar, int nivelActual)
    {
        if (panelReclutamiento == null) return;

        panelReclutamiento.SetActive(mostrar);
        if (!mostrar) return;

        RefrescarBotonesReclutamiento();
    }

    // ====================================================================
    // BOTONES DE RECLUTAR
    // El texto se genera con el coste REAL, el que cobra el castillo o el
    // edificio. Antes estaba escrito a mano en la escena y no coincidía (el
    // gladiador ponía 50/30/15 y cuesta 30/15/5), así que parecía que se
    // reclutaba sin tener los recursos. El botón se desactiva y el texto se
    // pone en rojo si faltan recursos o población.
    // ====================================================================
    private readonly Dictionary<TextMeshProUGUI, Color> coloresOriginales = new Dictionary<TextMeshProUGUI, Color>();
    private static readonly Color colorFalta = colorAviso;

    void RefrescarBotonesReclutamiento()
    {
        BaseMilitar castillo = ObtenerBaseJugador();
        if (castillo == null) return;

        if (panelReclutamiento != null && panelReclutamiento.activeSelf)
        {
            ConfigurarBotonReclutar(botonLeñador, "Leñador", castillo.costeLeñador, 0, 0, castillo);
            ConfigurarBotonReclutar(botonCaballero, "Caballero", castillo.costeCaballero, 0, 0, castillo);
        }

        if (edificioSeleccionado != null)
        {
            EdificioReclutamiento e = edificioSeleccionado;
            Tropa tropa = e.prefabTropa != null ? e.prefabTropa.GetComponent<Tropa>() : null;
            string nombre = tropa != null ? NombreVisible(tropa.tipo) : "tropa";

            // En modo prueba el edificio no cobra nada
            int m = e.modoPrueba ? 0 : e.costeMadera;
            int p = e.modoPrueba ? 0 : e.costePiedra;
            int o = e.modoPrueba ? 0 : e.costeOro;

            ConfigurarBotonReclutar(BotonReclutarDe(PanelDeEdificio(e)), nombre, m, p, o, castillo);
        }
    }

    void ConfigurarBotonReclutar(Button boton, string nombre, int madera, int piedra, int oro, BaseMilitar castillo)
    {
        if (boton == null) return;

        bool hayHueco = castillo.poblacionActual < castillo.poblacionMaxima;
        bool hayRecursos = castillo.madera >= madera && castillo.piedra >= piedra && castillo.oro >= oro;

        TextMeshProUGUI texto = boton.GetComponentInChildren<TextMeshProUGUI>(true);
        if (texto != null)
        {
            if (!coloresOriginales.ContainsKey(texto)) coloresOriginales[texto] = texto.color;

            string t = "Reclutar " + nombre + "\n" + (hayHueco ? TextoCoste(madera, piedra, oro) : "Sin población");

            texto.text = t;
            texto.color = (hayHueco && hayRecursos) ? coloresOriginales[texto] : colorFalta;
        }

        boton.interactable = hayHueco && hayRecursos;
    }

    // "30 madera · 15 piedra · 5 oro" (solo lo que cuesta algo)
    static string TextoCoste(int madera, int piedra, int oro)
    {
        List<string> partes = new List<string>();
        if (madera > 0) partes.Add(madera + " madera");
        if (piedra > 0) partes.Add(piedra + " piedra");
        if (oro > 0) partes.Add(oro + " oro");
        return partes.Count > 0 ? string.Join("  ·  ", partes) : "Gratis";
    }

    GameObject PanelDeEdificio(EdificioReclutamiento edificio)
    {
        switch (edificio.nombreEdificio)
        {
            case "Campamento Minero": return panelCampamentoMinero;
            case "Galeria de Tiro":   return panelGaleriaTiro;
            case "Gremio Comercial":  return panelGremioComercial;
            case "Coliseo":           return panelColiseo;
            default:                  return null;
        }
    }

    // El botón del panel que llama a BotonReclutarTropaEnEdificio
    static Button BotonReclutarDe(GameObject panel)
    {
        if (panel == null) return null;
        foreach (Button b in panel.GetComponentsInChildren<Button>(true))
        {
            for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
                if (b.onClick.GetPersistentMethodName(i) == nameof(BotonReclutarTropaEnEdificio)) return b;
        }
        return null;
    }
}