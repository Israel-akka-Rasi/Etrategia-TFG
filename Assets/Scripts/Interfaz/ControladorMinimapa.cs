using UnityEngine;
using UnityEngine.EventSystems;

// ============================================================================
// MINIMAPA
// Un clic en el minimapa abre el mapa ampliado; otro clic (o Escape) lo cierra.
//
// Al abrirse, el mapa ampliado se coloca en el hueco libre ENCIMA del panel
// inferior y se dibuja por delante de él. Antes tenía un tamaño fijo centrado
// en pantalla y el panel inferior lo tapaba en parte.
//
// También añade los marcadores de castillos y tropas (MarcadoresMinimapa) a la
// imagen del minimapa. Todo es interfaz: no afecta a la simulación ni a lo que
// observa el agente.
// ============================================================================
public class ControladorMinimapa : MonoBehaviour, IPointerClickHandler
{
    [Header("Arrastra aquí el Mapa Ampliado")]
    public GameObject mapaAmpliado;

    [Header("Colocación del mapa ampliado")]
    [Tooltip("Panel inferior de la interfaz. Si se deja vacío se detecta solo: es el panel que contiene este minimapa.")]
    public RectTransform panelInferior;
    [Tooltip("Separación, en píxeles de pantalla, con el panel inferior y con el borde superior.")]
    public float margen = 20f;
    [Tooltip("Ancho máximo del mapa ampliado, como fracción del ancho de pantalla.")]
    [Range(0.3f, 1f)] public float fraccionMaximaAncho = 0.8f;
    [Tooltip("Orden de dibujo del mapa ampliado: por encima del resto de la interfaz.")]
    public int ordenDibujo = 100;

    [Tooltip("Margen entre el borde del marco y la imagen del mapa")]
    public float bordeInterior = 12f;

    [Header("Marcadores")]
    public bool mostrarMarcadores = true;

    private Vector2Int tamanoPantalla;

    // ¿Este controlador es el del propio mapa ampliado (el que lo cierra)?
    bool EstoyDentroDelMapaAmpliado()
    {
        return mapaAmpliado != null && transform.IsChildOf(mapaAmpliado.transform);
    }

    void Start()
    {
        // Al empezar la partida el mapa grande está oculto. Solo lo oculta el
        // minimapa pequeño: si lo hiciera también el controlador que vive dentro
        // del mapa ampliado, este se cerraría solo la primera vez que se abre.
        if (mapaAmpliado != null && !EstoyDentroDelMapaAmpliado())
            mapaAmpliado.SetActive(false);

        if (mostrarMarcadores && GetComponent<MarcadoresMinimapa>() == null)
            gameObject.AddComponent<MarcadoresMinimapa>();
    }

    void Update()
    {
        if (mapaAmpliado == null || EstoyDentroDelMapaAmpliado() || !mapaAmpliado.activeSelf) return;

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            mapaAmpliado.SetActive(false);
            return;
        }

        // Si cambia el tamaño de la ventana con el mapa abierto, se recoloca
        if (tamanoPantalla.x != Screen.width || tamanoPantalla.y != Screen.height)
            ColocarMapaAmpliado();
    }

    // Detecta el clic sobre el minimapa
    public void OnPointerClick(PointerEventData eventData)
    {
        if (mapaAmpliado == null) return;

        bool abrir = !mapaAmpliado.activeSelf;
        mapaAmpliado.SetActive(abrir);
        if (abrir) ColocarMapaAmpliado();
    }

    // Coloca el mapa ampliado en el hueco entre el panel inferior y el borde
    // superior de la pantalla, cuadrado y centrado en horizontal.
    public void ColocarMapaAmpliado()
    {
        RectTransform marco = mapaAmpliado != null ? mapaAmpliado.transform as RectTransform : null;
        RectTransform padre = marco != null ? marco.parent as RectTransform : null;
        if (marco == null || padre == null) return;

        tamanoPantalla = new Vector2Int(Screen.width, Screen.height);

        // 1. Delante del resto de la interfaz. El mapa ampliado y el panel
        //    inferior están en Canvas distintos con el mismo orden, así que el
        //    resultado dependía del orden de creación. Un Canvas propio con
        //    orden explícito lo resuelve (y necesita su GraphicRaycaster para
        //    que el clic que lo cierra siga funcionando).
        Canvas propio = mapaAmpliado.GetComponent<Canvas>();
        if (propio == null)
        {
            propio = mapaAmpliado.AddComponent<Canvas>();
            mapaAmpliado.AddComponent<UnityEngine.UI.GraphicRaycaster>();
        }
        propio.overrideSorting = true;
        propio.sortingOrder = ordenDibujo;

        // 2. Hueco disponible, en píxeles de pantalla
        Canvas.ForceUpdateCanvases();
        float suelo = margen;
        RectTransform panel = panelInferior != null ? panelInferior : DetectarPanelInferior();
        if (panel != null)
        {
            Vector3[] esquinas = new Vector3[4];
            panel.GetWorldCorners(esquinas); // 0 abajo-izq, 1 arriba-izq, 2 arriba-der, 3 abajo-der
            suelo = RectTransformUtility.WorldToScreenPoint(CamaraDe(panel), esquinas[1]).y + margen;
        }
        float techo = Screen.height - margen;
        float lado = Mathf.Min(techo - suelo, Screen.width * fraccionMaximaAncho);

        // Pantallas muy bajas: antes que un mapa diminuto, se centra y se acepta solapar
        if (lado < 150f)
        {
            lado = Mathf.Min(Screen.width, Screen.height) * 0.6f;
            suelo = (Screen.height - lado) * 0.5f;
            techo = suelo + lado;
        }
        Vector2 centro = new Vector2(Screen.width * 0.5f, (suelo + techo) * 0.5f);

        // 3. De píxeles de pantalla a coordenadas del padre del marco
        Camera camaraPadre = CamaraDe(padre);
        Vector2 abajoIzq, arribaDer;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(padre, centro - Vector2.one * (lado * 0.5f), camaraPadre, out abajoIzq);
        RectTransformUtility.ScreenPointToLocalPointInRectangle(padre, centro + Vector2.one * (lado * 0.5f), camaraPadre, out arribaDer);

        marco.anchorMin = new Vector2(0.5f, 0.5f);
        marco.anchorMax = new Vector2(0.5f, 0.5f);
        marco.pivot = new Vector2(0.5f, 0.5f);
        marco.sizeDelta = arribaDer - abajoIzq;
        marco.anchoredPosition = (abajoIzq + arribaDer) * 0.5f - padre.rect.center;

        // 4. La imagen del mapa ocupa todo el marco menos un borde fino
        //    (antes tenía un tamaño fijo y no crecía con el marco)
        foreach (UnityEngine.UI.RawImage img in mapaAmpliado.GetComponentsInChildren<UnityEngine.UI.RawImage>(true))
        {
            if (img.gameObject == mapaAmpliado) continue;
            RectTransform r = img.rectTransform;
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.pivot = new Vector2(0.5f, 0.5f);
            r.offsetMin = new Vector2(bordeInterior, bordeInterior);
            r.offsetMax = new Vector2(-bordeInterior, -bordeInterior);
        }
    }

    // El panel inferior es el hijo directo del Canvas raíz que contiene este minimapa
    RectTransform DetectarPanelInferior()
    {
        Transform t = transform;
        while (t.parent != null)
        {
            Canvas c = t.parent.GetComponent<Canvas>();
            if (c != null && c.isRootCanvas) return t as RectTransform;
            t = t.parent;
        }
        return null;
    }

    static Camera CamaraDe(RectTransform rt)
    {
        Canvas c = rt.GetComponentInParent<Canvas>();
        if (c == null) return null;
        c = c.rootCanvas;
        return c.renderMode == RenderMode.ScreenSpaceOverlay ? null : c.worldCamera;
    }
}
