using TMPro;
using UnityEditor;
using UnityEngine;

// Atajos para revisar la interfaz en modo Play sin tener que jugar hasta
// llegar a cada pantalla: abren cada panel tal y como lo haría el juego.
// Solo afectan a la partida en curso; al salir de Play todo vuelve a su estado.
public static class VistaPreviaUI
{
    const string RAIZ = "Herramientas/Interfaz/Vista previa (en Play)/";

    static UIManager UI => Object.FindFirstObjectByType<UIManager>();

    [MenuItem(RAIZ + "Panel del castillo")]
    static void Castillo()
    {
        UIManager ui = UI; if (ui == null) return;
        ui.CerrarTodosLosPaneles();
        ui.CerrarMenuEdificio();
        ui.MostrarPanelReclutamiento(true, 1);
    }

    [MenuItem(RAIZ + "Panel de construcción")]
    static void Construccion()
    {
        UIManager ui = UI; if (ui == null) return;
        ui.CerrarTodosLosPaneles();
        ui.CerrarMenuEdificio();
        ui.AbrirPanelConstruccion();
    }

    [MenuItem(RAIZ + "Menú de edificio (Galería de tiro)")]
    static void Edificio()
    {
        UIManager ui = UI; if (ui == null) return;
        ui.CerrarTodosLosPaneles();
        ui.CerrarMenuEdificio();
        if (ui.panelGaleriaTiro != null) ui.panelGaleriaTiro.SetActive(true);
    }

    [MenuItem(RAIZ + "Ficha de tropa")]
    static void Ficha()
    {
        UIManager ui = UI; if (ui == null) return;
        Tropa elegida = null;
        foreach (Tropa t in Object.FindObjectsByType<Tropa>(FindObjectsSortMode.None))
        {
            // Del jugador (equipo 0) y que no sea recolector, para ver el daño
            if (!t.gameObject.activeInHierarchy || t.equipo != 0) continue;
            if (elegida == null || (!t.EsRecolector() && elegida.EsRecolector())) elegida = t;
        }
        if (elegida == null) { Debug.LogWarning("Vista previa: no hay ninguna tropa en la escena."); return; }
        ui.MostrarInfoTropa(elegida, 10);
        Selection.activeGameObject = elegida.gameObject;
    }

    [MenuItem(RAIZ + "Mapa ampliado")]
    static void Mapa()
    {
        foreach (ControladorMinimapa c in Object.FindObjectsByType<ControladorMinimapa>(FindObjectsSortMode.None))
        {
            if (c.mapaAmpliado == null || c.transform.IsChildOf(c.mapaAmpliado.transform)) continue;
            bool abrir = !c.mapaAmpliado.activeSelf;
            c.mapaAmpliado.SetActive(abrir);
            if (abrir) c.ColocarMapaAmpliado();
            return;
        }
    }

    [MenuItem(RAIZ + "Pantalla de victoria")]
    static void Victoria()
    {
        GameManager gm = Object.FindFirstObjectByType<GameManager>(); if (gm == null) return;
        SerializedObject so = new SerializedObject(gm);
        GameObject panel = so.FindProperty("panelFinJuego")?.objectReferenceValue as GameObject;
        TMP_Text texto = so.FindProperty("textoResultado")?.objectReferenceValue as TMP_Text;
        if (panel != null) panel.SetActive(!panel.activeSelf);
        if (texto != null) texto.text = "¡VICTORIA!";
    }

    // Vuelca el orden de dibujo de cada Canvas y Image de primer nivel a Logs/diagnostico_ui.txt
    [MenuItem(RAIZ + "Diagnóstico de Canvas")]
    static void Diagnostico()
    {
        var sb = new System.Text.StringBuilder();
        foreach (Canvas c in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            sb.AppendLine($"{Ruta(c.transform)} | activo={c.gameObject.activeInHierarchy} enabled={c.enabled} root={c.isRootCanvas} override={c.overrideSorting} order={c.sortingOrder} rendered={c.renderOrder} mode={c.renderMode}");
        }
        GameManager gm = Object.FindFirstObjectByType<GameManager>();
        if (gm != null && gm.panelFinJuego != null)
        {
            foreach (UnityEngine.UI.Graphic g in gm.panelFinJuego.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
                sb.AppendLine($"  G {Ruta(g.transform)} enabled={g.enabled} color={g.color} canvas={(g.canvas != null ? g.canvas.name : "null")} depth={g.depth} alpha={g.canvasRenderer.GetAlpha()} rect={g.rectTransform.rect}");
        }
        string ruta = System.IO.Path.Combine(Application.dataPath, "../Logs/diagnostico_ui.txt");
        System.IO.File.WriteAllText(ruta, sb.ToString());
        Debug.Log("Diagnóstico guardado en " + ruta);
    }

    static string Ruta(Transform t) => t.parent == null ? t.name : Ruta(t.parent) + "/" + t.name;

    // Guarda lo que muestra la vista Game, a la resolución elegida en su desplegable
    // (aunque la ventana sea más pequeña), en la carpeta Capturas del proyecto.
    [MenuItem(RAIZ + "Guardar captura (PNG)")]
    static void Captura()
    {
        string carpeta = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "../Capturas"));
        System.IO.Directory.CreateDirectory(carpeta);
        string ruta = System.IO.Path.Combine(carpeta, "captura_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
        ScreenCapture.CaptureScreenshot(ruta);
        Debug.Log("Captura guardada en " + ruta);
    }

    [MenuItem(RAIZ + "Cerrar todo")]
    static void Cerrar()
    {
        UIManager ui = UI; if (ui == null) return;
        ui.CerrarTodosLosPaneles();
        ui.CerrarMenuEdificio();
        ui.OcultarPanelSeleccion();
    }

    [MenuItem(RAIZ + "Panel del castillo", true)]
    [MenuItem(RAIZ + "Panel de construcción", true)]
    [MenuItem(RAIZ + "Menú de edificio (Galería de tiro)", true)]
    [MenuItem(RAIZ + "Ficha de tropa", true)]
    [MenuItem(RAIZ + "Mapa ampliado", true)]
    [MenuItem(RAIZ + "Pantalla de victoria", true)]
    [MenuItem(RAIZ + "Cerrar todo", true)]
    [MenuItem(RAIZ + "Guardar captura (PNG)", true)]
    [MenuItem(RAIZ + "Diagnóstico de Canvas", true)]
    static bool SoloEnPlay() => EditorApplication.isPlaying;
}
