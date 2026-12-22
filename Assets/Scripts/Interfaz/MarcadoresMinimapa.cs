using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// ============================================================================
// MARCADORES DEL MINIMAPA
// Dibuja sobre la imagen del minimapa un rombo por castillo, del color de su
// bando, y un punto por tropa. Así se distingue de un vistazo dónde está cada
// base y hacia dónde se mueven los ejércitos.
//
// Lo añade ControladorMinimapa al empezar, tanto al minimapa pequeño como al
// ampliado: no hay que configurar nada en la escena. Solo es interfaz: no
// afecta a la simulación ni a lo que observa el agente.
// ============================================================================
[RequireComponent(typeof(RectTransform))]
public class MarcadoresMinimapa : MonoBehaviour
{
    [Header("Qué se muestra")]
    public bool mostrarTropas = true;

    [Header("Tamaño (fracción del lado del mapa)")]
    [Range(0.02f, 0.2f)] public float tamanoCastillo = 0.07f;
    [Range(0.005f, 0.05f)] public float tamanoTropa = 0.018f;
    public float tamanoMinimoCastillo = 12f; // en unidades de la interfaz
    public float tamanoMinimoTropa = 3f;

    [Header("Actualización")]
    public float intervalo = 0.25f; // en segundos reales: funciona aunque el juego esté en pausa

    private RectTransform rt;
    private RawImage imagen;
    private RectTransform capaTropas;
    private RectTransform capaCastillos;
    private Camera camara;
    private float proxima;

    private readonly Dictionary<BaseMilitar, RectTransform> castillos = new Dictionary<BaseMilitar, RectTransform>();
    private readonly List<Image> puntos = new List<Image>();
    private readonly List<BaseMilitar> aBorrar = new List<BaseMilitar>();

    void Awake()
    {
        rt = (RectTransform)transform;
        imagen = GetComponent<RawImage>();

        // Dos capas: los castillos se dibujan siempre por encima de las tropas
        capaTropas = CrearCapa("MarcadoresTropas");
        capaCastillos = CrearCapa("MarcadoresCastillos");
    }

    RectTransform CrearCapa(string nombre)
    {
        GameObject go = new GameObject(nombre, typeof(RectTransform));
        RectTransform capa = (RectTransform)go.transform;
        capa.SetParent(transform, false);
        capa.anchorMin = Vector2.zero;
        capa.anchorMax = Vector2.one;
        capa.offsetMin = Vector2.zero;
        capa.offsetMax = Vector2.zero;
        capa.SetAsLastSibling();
        return capa;
    }

    void OnEnable()
    {
        proxima = 0f; // al abrir el mapa ampliado se pinta enseguida
    }

    void LateUpdate()
    {
        if (Time.unscaledTime < proxima) return;
        proxima = Time.unscaledTime + intervalo;
        Actualizar();
    }

    Camera Camara()
    {
        if (camara == null)
        {
            AjustarCamaraMinimapa ajuste = FindFirstObjectByType<AjustarCamaraMinimapa>();
            if (ajuste != null) camara = ajuste.GetComponent<Camera>();
        }
        return camara;
    }

    // Posición en el mundo -> punto de la imagen (0..1). Falso si queda fuera.
    bool PuntoEnImagen(Vector3 mundo, out Vector2 punto)
    {
        Vector3 vp = camara.WorldToViewportPoint(mundo);
        Rect uv = imagen != null ? imagen.uvRect : new Rect(0f, 0f, 1f, 1f);
        punto = new Vector2((vp.x - uv.x) / uv.width, (vp.y - uv.y) / uv.height);
        return punto.x >= 0f && punto.x <= 1f && punto.y >= 0f && punto.y <= 1f;
    }

    void Actualizar()
    {
        AreaPartida area = AreaPartida.AreaVisible();
        bool listo = area != null && Camara() != null;
        capaTropas.gameObject.SetActive(listo && mostrarTropas);
        capaCastillos.gameObject.SetActive(listo);
        if (!listo) return;

        float lado = Mathf.Min(rt.rect.width, rt.rect.height);

        // --- Tropas ---
        int usados = 0;
        if (mostrarTropas)
        {
            float t = Mathf.Max(tamanoMinimoTropa, lado * tamanoTropa);
            foreach (Tropa tropa in area.Tropas())
            {
                if (tropa == null || !tropa.gameObject.activeInHierarchy) continue;
                Vector2 p;
                if (!PuntoEnImagen(tropa.transform.position, out p)) continue;

                Image punto = Punto(usados++);
                Colocar(punto.rectTransform, p, t);
                punto.color = ColorEquipo.De(tropa.equipo);
            }
        }
        for (int i = usados; i < puntos.Count; i++) puntos[i].gameObject.SetActive(false);

        // --- Castillos ---
        List<BaseMilitar> bases = area.Bases();

        aBorrar.Clear();
        foreach (KeyValuePair<BaseMilitar, RectTransform> par in castillos)
            if (par.Key == null || !bases.Contains(par.Key)) aBorrar.Add(par.Key);
        foreach (BaseMilitar b in aBorrar)
        {
            if (castillos[b] != null) Destroy(castillos[b].gameObject);
            castillos.Remove(b);
        }

        float tc = Mathf.Max(tamanoMinimoCastillo, lado * tamanoCastillo);
        foreach (BaseMilitar b in bases)
        {
            RectTransform marca = Castillo(b);
            Vector2 p = Vector2.zero;
            bool visible = !b.Eliminada && PuntoEnImagen(b.transform.position, out p);
            marca.gameObject.SetActive(visible);
            if (visible) Colocar(marca, p, tc);
        }
    }

    static void Colocar(RectTransform r, Vector2 puntoNormalizado, float tamano)
    {
        r.anchorMin = puntoNormalizado;
        r.anchorMax = puntoNormalizado;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.anchoredPosition = Vector2.zero;
        r.sizeDelta = new Vector2(tamano, tamano);
    }

    static Image CrearImagen(string nombre, Transform padre)
    {
        GameObject go = new GameObject(nombre, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(padre, false);
        Image img = go.GetComponent<Image>();
        img.raycastTarget = false; // los clics siguen llegando al minimapa
        return img;
    }

    Image Punto(int indice)
    {
        while (puntos.Count <= indice) puntos.Add(CrearImagen("Tropa", capaTropas));
        Image p = puntos[indice];
        p.gameObject.SetActive(true);
        return p;
    }

    // Rombo con borde oscuro y relleno del color del bando
    RectTransform Castillo(BaseMilitar b)
    {
        RectTransform marca;
        if (castillos.TryGetValue(b, out marca) && marca != null) return marca;

        Image borde = CrearImagen("Castillo" + b.equipo, capaCastillos);
        borde.color = new Color(0.08f, 0.08f, 0.08f, 0.95f);
        marca = borde.rectTransform;
        marca.localRotation = Quaternion.Euler(0f, 0f, 45f);

        Image relleno = CrearImagen("Relleno", marca);
        relleno.color = ColorEquipo.De(b.equipo);
        RectTransform r = relleno.rectTransform;
        r.anchorMin = new Vector2(0.18f, 0.18f);
        r.anchorMax = new Vector2(0.82f, 0.82f);
        r.offsetMin = Vector2.zero;
        r.offsetMax = Vector2.zero;

        castillos[b] = marca;
        return marca;
    }
}
