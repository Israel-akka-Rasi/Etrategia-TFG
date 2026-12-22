using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// ============================================================================
// HERRAMIENTAS DE TROPAS (solo editor)
// Menú Herramientas > Tropas:
//
//   1. Asignar un modelo a cada tropa
//      Hasta ahora las seis tropas aliadas usaban el modelo Knight y en el
//      juego se veían iguales. Cada tipo recibe uno de los seis personajes
//      del pack KayKit Adventurers (ver tabla MODELOS). Se sustituye solo el
//      modelo visual: colisionador, agente de navegación, scripts, barra de
//      vida y estadísticas no cambian.
//
//   2. Generar retratos
//      Renderiza la cabeza de cada tropa y asigna la imagen a su campo
//      retratoTropa, que es la que muestra la ficha de la interfaz.
//
//   3. Restaurar el modelo Knight en todas (deshace el paso 1)
//
// Todo es visual: no cambia la simulación ni lo que observa el agente. Aun así,
// los prefabs cambian: si algún día se recompila el ejecutable de
// entrenamiento, hay que pasar la prueba de regresión (anexo B de la memoria).
// ============================================================================
public static class HerramientasTropas
{
    const string CarpetaPrefabs = "Assets/Prefab/Aliados";
    const string CarpetaModelos = "Assets/Assets Descargados/Aliados/KayKit_Adventurers_2.0_FREE/Characters/fbx";
    const string CarpetaImagenes = "Assets/Prefab/Images";
    const string CarpetaRetratos = "Assets/Prefab/Images/Retratos";

    // Qué personaje lleva cada tipo de tropa
    static readonly Dictionary<TipoTropa, string> MODELOS = new Dictionary<TipoTropa, string>
    {
        { TipoTropa.Caballero, "Knight" },
        { TipoTropa.Arquero,   "Ranger" },
        { TipoTropa.Gladiador, "Barbarian" },
        { TipoTropa.Lenador,   "Rogue" },
        { TipoTropa.Minero,    "Rogue_Hooded" },
        { TipoTropa.Tesorero,  "Mage" },
    };

    // Retratos
    const int TamanoRetrato = 256;
    static readonly Color FondoRetrato = new Color(0.20f, 0.21f, 0.24f, 1f);
    const float CampoVision = 22f;
    const float GiroLateral = 20f; // grados: vista de tres cuartos, más natural que de frente

    // ------------------------------------------------------------------------
    // 1. MODELOS
    // ------------------------------------------------------------------------
    [MenuItem("Herramientas/Tropas/1. Asignar un modelo a cada tropa")]
    static void AsignarModelos()
    {
        if (!EditorUtility.DisplayDialog("Asignar modelos",
            "Se sustituirá el modelo visual de las seis tropas aliadas por un personaje distinto de KayKit Adventurers.\n\n" +
            "Solo cambia el aspecto. Se puede deshacer con 'Restaurar el modelo Knight en todas'.",
            "Asignar", "Cancelar")) return;

        CambiarModelos(false);
    }

    [MenuItem("Herramientas/Tropas/3. Restaurar el modelo Knight en todas")]
    static void RestaurarKnight()
    {
        if (!EditorUtility.DisplayDialog("Restaurar modelos",
            "Todas las tropas aliadas volverán a usar el modelo Knight.", "Restaurar", "Cancelar")) return;

        CambiarModelos(true);
    }

    static void CambiarModelos(bool todosKnight)
    {
        int cambiados = 0;
        foreach (string rutaPrefab in PrefabsDeTropas())
        {
            Tropa datos = AssetDatabase.LoadAssetAtPath<GameObject>(rutaPrefab).GetComponent<Tropa>();
            string nombreModelo = todosKnight ? "Knight" : ModeloDe(datos.tipo);
            if (nombreModelo == null) continue;

            string rutaModelo = $"{CarpetaModelos}/{nombreModelo}.fbx";
            GameObject modelo = AssetDatabase.LoadAssetAtPath<GameObject>(rutaModelo);
            if (modelo == null)
            {
                Debug.LogError($"[Tropas] No se encuentra el modelo {rutaModelo}");
                continue;
            }

            using (var edicion = new PrefabUtility.EditPrefabContentsScope(rutaPrefab))
            {
                GameObject raiz = edicion.prefabContentsRoot;
                Transform actual = BuscarModelo(raiz.transform);
                if (actual == null)
                {
                    Debug.LogError($"[Tropas] {rutaPrefab}: no se ha encontrado su modelo de KayKit; no se toca.");
                    continue;
                }

                if (actual.name == nombreModelo &&
                    PrefabUtility.GetCorrespondingObjectFromOriginalSource(actual.gameObject) == modelo)
                    continue; // ya tiene el modelo correcto

                // El nuevo modelo ocupa exactamente el lugar del anterior
                Vector3 posicion = actual.localPosition;
                Quaternion rotacion = actual.localRotation;
                Vector3 escala = actual.localScale;
                int orden = actual.GetSiblingIndex();
                Object.DestroyImmediate(actual.gameObject);

                GameObject nuevo = (GameObject)PrefabUtility.InstantiatePrefab(modelo, raiz.transform);
                nuevo.name = nombreModelo;
                nuevo.transform.localPosition = posicion;
                nuevo.transform.localRotation = rotacion;
                nuevo.transform.localScale = escala;
                nuevo.transform.SetSiblingIndex(orden);
            }

            cambiados++;
            Debug.Log($"[Tropas] {Path.GetFileNameWithoutExtension(rutaPrefab)} -> {nombreModelo}");
        }

        AssetDatabase.SaveAssets();
        EditorUtility.DisplayDialog("Modelos", $"Prefabs modificados: {cambiados}.\n\n" +
            (todosKnight ? "" : "Ahora genera los retratos: Herramientas > Tropas > 2. Generar retratos."), "Vale");
    }

    static string ModeloDe(TipoTropa tipo)
    {
        string nombre;
        return MODELOS.TryGetValue(tipo, out nombre) ? nombre : null;
    }

    // El modelo es el hijo que es una instancia de un FBX de la carpeta de personajes
    static Transform BuscarModelo(Transform raiz)
    {
        foreach (Transform hijo in raiz)
        {
            if (!PrefabUtility.IsAnyPrefabInstanceRoot(hijo.gameObject)) continue;
            string ruta = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(hijo.gameObject);
            if (!string.IsNullOrEmpty(ruta) && ruta.StartsWith(CarpetaModelos) && ruta.EndsWith(".fbx"))
                return hijo;
        }
        return null;
    }

    static List<string> PrefabsDeTropas()
    {
        List<string> rutas = new List<string>();
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { CarpetaPrefabs }))
        {
            string ruta = AssetDatabase.GUIDToAssetPath(guid);
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ruta);
            if (prefab != null && prefab.GetComponent<Tropa>() != null) rutas.Add(ruta);
        }
        return rutas;
    }

    // ------------------------------------------------------------------------
    // 2. RETRATOS
    // ------------------------------------------------------------------------
    [MenuItem("Herramientas/Tropas/2. Generar retratos")]
    static void GenerarRetratos()
    {
        if (!AssetDatabase.IsValidFolder(CarpetaImagenes))
            AssetDatabase.CreateFolder("Assets/Prefab", "Images");
        if (!AssetDatabase.IsValidFolder(CarpetaRetratos))
            AssetDatabase.CreateFolder(CarpetaImagenes, "Retratos");

        int hechos = 0;
        foreach (string rutaPrefab in PrefabsDeTropas())
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(rutaPrefab);
            Texture2D imagen = Renderizar(prefab);
            if (imagen == null)
            {
                Debug.LogError($"[Tropas] No se ha podido renderizar {prefab.name}");
                continue;
            }

            string rutaPng = $"{CarpetaRetratos}/Retrato_{prefab.name}.png";
            File.WriteAllBytes(rutaPng, imagen.EncodeToPNG());
            Object.DestroyImmediate(imagen);

            // Importar como sprite
            AssetDatabase.ImportAsset(rutaPng, ImportAssetOptions.ForceUpdate);
            TextureImporter importador = (TextureImporter)AssetImporter.GetAtPath(rutaPng);
            importador.textureType = TextureImporterType.Sprite;
            importador.spriteImportMode = SpriteImportMode.Single;
            importador.mipmapEnabled = false;
            importador.SaveAndReimport();
            Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(rutaPng);

            using (var edicion = new PrefabUtility.EditPrefabContentsScope(rutaPrefab))
            {
                edicion.prefabContentsRoot.GetComponent<Tropa>().retratoTropa = sprite;
            }
            hechos++;
        }

        AssetDatabase.SaveAssets();
        EditorUtility.DisplayDialog("Retratos", $"Retratos generados: {hechos}.\nEstán en {CarpetaRetratos}.", "Vale");
    }

    static Texture2D Renderizar(GameObject prefab)
    {
        PreviewRenderUtility escena = new PreviewRenderUtility();
        try
        {
            GameObject tropa = escena.InstantiatePrefabInScene(prefab);
            tropa.transform.position = Vector3.zero;
            tropa.transform.rotation = Quaternion.identity;

            // Fuera todo lo que no es el personaje: aro de selección, barra de vida, partículas
            Tropa datos = tropa.GetComponent<Tropa>();
            if (datos != null && datos.indicadorSeleccion != null) datos.indicadorSeleccion.SetActive(false);
            foreach (Canvas c in tropa.GetComponentsInChildren<Canvas>(true)) c.gameObject.SetActive(false);
            foreach (ParticleSystem p in tropa.GetComponentsInChildren<ParticleSystem>(true)) p.gameObject.SetActive(false);

            Bounds cabeza;
            if (!EncuadreCabeza(tropa, out cabeza)) return null;

            Camera camara = escena.camera;
            escena.cameraFieldOfView = CampoVision;
            camara.fieldOfView = CampoVision;
            camara.clearFlags = CameraClearFlags.SolidColor;
            camara.backgroundColor = FondoRetrato;

            // Distancia para que la cabeza (y un poco de hombros) llene el encuadre
            float alto = cabeza.size.y;
            float distancia = (alto * 0.5f) / Mathf.Tan(CampoVision * 0.5f * Mathf.Deg2Rad);
            Vector3 direccion = Quaternion.AngleAxis(GiroLateral, Vector3.up) * tropa.transform.forward;
            direccion = (direccion + Vector3.up * 0.12f).normalized;

            camara.transform.position = cabeza.center + direccion * distancia;
            camara.transform.LookAt(cabeza.center);
            camara.nearClipPlane = distancia * 0.05f;
            camara.farClipPlane = distancia * 10f;

            // Luz principal desde arriba y algo de lado; luz de relleno suave
            escena.lights[0].intensity = 1.3f;
            escena.lights[0].transform.rotation = Quaternion.LookRotation(-(direccion + Vector3.up * 0.8f + Vector3.Cross(Vector3.up, direccion) * 0.5f));
            escena.lights[1].intensity = 0.5f;
            escena.lights[1].transform.rotation = Quaternion.LookRotation(-(direccion - Vector3.Cross(Vector3.up, direccion)));
            escena.ambientColor = new Color(0.35f, 0.35f, 0.38f);

            escena.BeginStaticPreview(new Rect(0, 0, TamanoRetrato, TamanoRetrato));
            escena.Render(true, false);
            return escena.EndStaticPreview();
        }
        finally
        {
            escena.Cleanup();
        }
    }

    // Caja que hay que encuadrar. Los personajes de KayKit tienen la cabeza y el
    // casco o sombrero como piezas con nombre propio (Knight_Head, Mage_Hat...).
    // Si no se encuentran, se usa la parte superior del personaje.
    static bool EncuadreCabeza(GameObject tropa, out Bounds caja)
    {
        caja = new Bounds();
        bool hayCabeza = false, hayCuerpo = false;
        Bounds cuerpo = new Bounds();

        foreach (Renderer r in tropa.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (r is SpriteRenderer || r is LineRenderer || r is ParticleSystemRenderer) continue;

            if (!hayCuerpo) { cuerpo = r.bounds; hayCuerpo = true; }
            else cuerpo.Encapsulate(r.bounds);

            // Se mira solo la última parte del nombre: "Rogue_Hooded_Body" contiene
            // "hood" pero es el cuerpo; su pieza es "Body".
            string n = r.gameObject.name.ToLowerInvariant();
            int guion = n.LastIndexOf('_');
            string pieza = guion >= 0 ? n.Substring(guion + 1) : n;
            if (pieza == "head" || pieza == "helmet" || pieza == "hat" || pieza == "hood")
            {
                if (!hayCabeza) { caja = r.bounds; hayCabeza = true; }
                else caja.Encapsulate(r.bounds);
            }
        }

        if (!hayCuerpo) return false;

        if (hayCabeza)
        {
            // Un poco más de margen por abajo para que entren los hombros
            float alto = caja.size.y;
            caja.Encapsulate(caja.center - Vector3.up * alto * 0.85f);
            caja.Expand(new Vector3(0f, alto * 0.15f, 0f));
        }
        else
        {
            float alto = cuerpo.size.y * 0.42f;
            caja = new Bounds(new Vector3(cuerpo.center.x, cuerpo.max.y - alto * 0.5f, cuerpo.center.z),
                              new Vector3(cuerpo.size.x, alto, cuerpo.size.z));
        }
        return true;
    }
}
