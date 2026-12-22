using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

// ============================================================================
// TEMA MEDIEVAL DE LA INTERFAZ (solo editor)
// Menú Herramientas > Interfaz > Aplicar tema medieval (piedra y hierro)
//
// Rehace el aspecto y la distribución de la interfaz de la escena abierta:
// barra inferior de piedra con placas (recursos con iconos, castillo, ficha de
// tropa con barra de vida), ventanas de reclutamiento y construcción con
// título, botones de piedra granate, marcos de hierro para los mapas,
// estandarte de fin de partida y fuente Cardo.
//
// - NO borra ni sustituye ningún objeto existente: los recoloca y cambia su
//   aspecto, así que todas las referencias (UIManager, GameManager, botones)
//   siguen funcionando. Lo nuevo se crea con el prefijo "TM_".
// - Se puede volver a aplicar: reutiliza lo que ya creó.
// - Ctrl+Z lo deshace entero. Además, la primera vez guarda una copia de la
//   escena en Assets/Scenes/Juego_antes_tema.unity.
//
// Solo es interfaz: no cambia nada de la simulación ni de lo que observa el
// agente. Aun así es un cambio de escena: si se recompila el ejecutable de
// entrenamiento, hay que pasar la prueba de regresión.
// ============================================================================
public static class TemaMedievalUI
{
    const string Carpeta = "Assets/UI/TemaMedieval";
    const string CarpetaSprites = Carpeta + "/Sprites";
    const string CarpetaFuentes = Carpeta + "/Fuentes";

    // Paleta
    static readonly Color Crema = new Color(0.91f, 0.84f, 0.67f);
    static readonly Color Oro = new Color(0.89f, 0.71f, 0.33f);
    static readonly Color CremaTenue = new Color(0.91f, 0.84f, 0.67f, 0.45f);

    static TMP_FontAsset fuenteNegrita, fuenteNormal;
    static readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>();

    // Bordes 9-slice de cada sprite (izquierda, abajo, derecha, arriba)
    static readonly Dictionary<string, Vector4> BORDES = new Dictionary<string, Vector4>
    {
        { "ui_ventana",          new Vector4(28, 28, 28, 28) },
        { "ui_placa",            new Vector4(16, 16, 16, 16) },
        { "ui_banda_hierro",     new Vector4(24, 0, 24, 0) },
        { "ui_boton_normal",     new Vector4(14, 14, 14, 14) },
        { "ui_boton_resaltado",  new Vector4(14, 14, 14, 14) },
        { "ui_boton_pulsado",    new Vector4(14, 14, 14, 14) },
        { "ui_boton_inactivo",   new Vector4(14, 14, 14, 14) },
        { "ui_marco_mapa",       new Vector4(22, 22, 22, 22) },
        { "ui_marco_retrato",    new Vector4(10, 10, 10, 10) },
        { "ui_barra_fondo",      new Vector4(6, 6, 6, 6) },
        { "ui_separador",        new Vector4(40, 0, 40, 0) },
        { "ui_estandarte",       new Vector4(48, 48, 48, 48) },
        { "ui_caja_seleccion",   new Vector4(4, 4, 4, 4) },
    };

    [MenuItem("Herramientas/Interfaz/Aplicar tema medieval (piedra y hierro)")]
    static void Aplicar()
    {
        if (!EditorUtility.DisplayDialog("Tema medieval",
            "Se cambiará el aspecto y la distribución de la interfaz de la escena abierta.\n\n" +
            "Se puede deshacer con Ctrl+Z, y la primera vez se guarda una copia de la escena (Juego_antes_tema.unity).",
            "Aplicar", "Cancelar")) return;

        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        if (!PrepararRecursos()) return;
        CopiaDeSeguridad();

        Undo.IncrementCurrentGroup();
        Undo.SetCurrentGroupName("Tema medieval");
        int grupo = Undo.GetCurrentGroup();

        Canvas interfaz = CanvasRaiz("Canvas Interfaz");
        Canvas pantalla = CanvasRaiz("CanvasPantalla");
        Canvas seleccion = CanvasRaiz("Canvas");
        UIManager ui = Object.FindFirstObjectByType<UIManager>(FindObjectsInactive.Include);

        if (interfaz == null || ui == null)
        {
            EditorUtility.DisplayDialog("Tema medieval", "No encuentro 'Canvas Interfaz' o el UIManager en la escena abierta.", "Vale");
            return;
        }

        BarraInferior(interfaz.transform, ui);
        Ventanas(interfaz.transform, ui);
        if (pantalla != null) Pantalla(pantalla.transform);
        if (seleccion != null)
        {
            Image caja = Buscar(seleccion.transform, "CajaSeleccion")?.GetComponent<Image>();
            if (caja != null) Imagen(caja, "ui_caja_seleccion", Image.Type.Sliced);
        }

        // Fuente para cualquier texto que no se haya tocado
        foreach (Canvas c in new[] { interfaz, pantalla, seleccion })
        {
            if (c == null) continue;
            foreach (TextMeshProUGUI t in c.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                if (t.font == fuenteNegrita || t.font == fuenteNormal) continue;
                Undo.RecordObject(t, "Tema");
                t.font = fuenteNegrita;
                t.fontStyle = FontStyles.Normal;
            }
        }

        Undo.CollapseUndoOperations(grupo);
        EditorSceneManager.MarkSceneDirty(interfaz.gameObject.scene);
        EditorUtility.DisplayDialog("Tema medieval", "Tema aplicado. Guarda la escena (Ctrl+S) para conservarlo.", "Vale");
    }

    // ========================================================================
    // RECURSOS: sprites y fuentes
    // ========================================================================
    static bool PrepararRecursos()
    {
        sprites.Clear();
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { CarpetaSprites }))
        {
            string ruta = AssetDatabase.GUIDToAssetPath(guid);
            string nombre = Path.GetFileNameWithoutExtension(ruta);
            TextureImporter imp = (TextureImporter)AssetImporter.GetAtPath(ruta);
            if (imp == null) continue;

            Vector4 borde;
            BORDES.TryGetValue(nombre, out borde);
            bool repetible = nombre == "ui_piedra_repetible";

            bool cambiar = imp.textureType != TextureImporterType.Sprite || imp.spriteBorder != borde
                        || imp.mipmapEnabled || imp.textureCompression != TextureImporterCompression.Uncompressed
                        || (repetible && imp.wrapMode != TextureWrapMode.Repeat);
            if (cambiar)
            {
                imp.textureType = TextureImporterType.Sprite;
                imp.spriteImportMode = SpriteImportMode.Single;
                imp.spriteBorder = borde;
                imp.mipmapEnabled = false;
                imp.alphaIsTransparency = true;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.filterMode = FilterMode.Bilinear;
                imp.wrapMode = repetible ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                // Un sprite repetible no puede ir en un atlas con margen: malla completa
                if (repetible)
                {
                    TextureImporterSettings ajustes = new TextureImporterSettings();
                    imp.ReadTextureSettings(ajustes);
                    ajustes.spriteMeshType = SpriteMeshType.FullRect;
                    imp.SetTextureSettings(ajustes);
                }
                imp.SaveAndReimport();
            }

            Sprite s = AssetDatabase.LoadAssetAtPath<Sprite>(ruta);
            if (s != null) sprites[nombre] = s;
        }

        if (!sprites.ContainsKey("ui_ventana"))
        {
            EditorUtility.DisplayDialog("Tema medieval", $"No encuentro los sprites del tema en {CarpetaSprites}.", "Vale");
            return false;
        }

        fuenteNegrita = Fuente("Cardo-Bold");
        fuenteNormal = Fuente("Cardo-Regular");
        if (fuenteNegrita == null) fuenteNegrita = TMP_Settings.defaultFontAsset;
        if (fuenteNormal == null) fuenteNormal = fuenteNegrita;
        return true;
    }

    // Crea (una sola vez) el TMP_FontAsset dinámico a partir del .ttf
    static TMP_FontAsset Fuente(string nombre)
    {
        string rutaAsset = $"{CarpetaFuentes}/{nombre} SDF.asset";
        TMP_FontAsset existente = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(rutaAsset);
        if (existente != null) return existente;

        Font ttf = AssetDatabase.LoadAssetAtPath<Font>($"{CarpetaFuentes}/{nombre}.ttf");
        if (ttf == null)
        {
            Debug.LogWarning($"[Tema] No encuentro {CarpetaFuentes}/{nombre}.ttf; se usa la fuente por defecto.");
            return null;
        }

        TMP_FontAsset fa = TMP_FontAsset.CreateFontAsset(ttf);
        if (fa == null) return null;
        fa.name = nombre + " SDF";
        AssetDatabase.CreateAsset(fa, rutaAsset);

        // La textura del atlas y el material tienen que guardarse dentro del asset
        if (fa.atlasTextures != null && fa.atlasTextures.Length > 0 && fa.atlasTextures[0] != null)
        {
            fa.atlasTextures[0].name = nombre + " Atlas";
            AssetDatabase.AddObjectToAsset(fa.atlasTextures[0], fa);
        }
        if (fa.material != null)
        {
            fa.material.name = nombre + " Material";
            AssetDatabase.AddObjectToAsset(fa.material, fa);
        }
        EditorUtility.SetDirty(fa);
        AssetDatabase.SaveAssets();
        return fa;
    }

    static void CopiaDeSeguridad()
    {
        string ruta = EditorSceneManager.GetActiveScene().path;
        if (string.IsNullOrEmpty(ruta)) return;
        string copia = Path.Combine(Path.GetDirectoryName(ruta), Path.GetFileNameWithoutExtension(ruta) + "_antes_tema.unity").Replace('\\', '/');
        if (!File.Exists(copia)) AssetDatabase.CopyAsset(ruta, copia);
    }

    // ========================================================================
    // BARRA INFERIOR
    // ========================================================================
    static void BarraInferior(Transform canvas, UIManager ui)
    {
        RectTransform barra = Buscar(canvas, "PanelDashboard") as RectTransform;
        if (barra == null) return;

        Colocar(barra, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), Vector2.zero, new Vector2(0, 190));
        Imagen(barra.GetComponent<Image>(), "ui_piedra_repetible", Image.Type.Tiled);

        RectTransform banda = Hijo(barra, "TM_Banda");
        Colocar(banda, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0, 14));
        Imagen(Img(banda), "ui_banda_hierro", Image.Type.Sliced);
        Orden(banda, -1);

        // --- Minimapa ---
        RectTransform marco = Buscar(barra, "MarcoMinimapa") as RectTransform;
        if (marco != null)
        {
            Colocar(marco, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(16, 12), new Vector2(166, 166));
            Imagen(marco.GetComponent<Image>(), "ui_marco_mapa", Image.Type.Sliced);
            Shadow sombra = marco.GetComponent<Shadow>();
            if (sombra != null) { Undo.RecordObject(sombra, "Tema"); sombra.enabled = false; }
            RectTransform hueco = Buscar(marco, "HuecoMapa") as RectTransform;
            if (hueco != null) Estirar(hueco, 12);
            FondoMapa(marco);
        }

        // --- Recursos ---
        RectTransform recursos = Hijo(barra, "TM_PlacaRecursos");
        Colocar(recursos, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(196, 12), new Vector2(380, 166));
        Imagen(Img(recursos), "ui_placa", Image.Type.Sliced);
        string[] textos = { "TxtPoblacion", "TxtMadera", "TxtPiedra", "TxtOro" };
        string[] iconos = { "icono_poblacion", "icono_madera", "icono_piedra", "icono_oro" };
        for (int i = 0; i < textos.Length; i++)
        {
            float y = -14 - i * 37;
            RectTransform icono = Hijo(recursos, "TM_" + iconos[i]);
            Colocar(icono, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(16, y), new Vector2(34, 34));
            Image img = Img(icono);
            Imagen(img, iconos[i], Image.Type.Simple);
            img.preserveAspect = true;

            TextMeshProUGUI t = Texto(barra, textos[i]);
            if (t == null) continue;
            Reubicar(t.rectTransform, recursos);
            Colocar(t.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(62, y), new Vector2(-78, 34));
            Estilo(t, fuenteNegrita, 26, Crema, TextAlignmentOptions.MidlineLeft);
        }

        // --- Castillo ---
        RectTransform castillo = Hijo(barra, "TM_PlacaCastillo");
        Colocar(castillo, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(590, 12), new Vector2(420, 166));
        Imagen(Img(castillo), "ui_placa", Image.Type.Sliced);
        RectTransform iconoCastillo = Hijo(castillo, "TM_icono_castillo");
        Colocar(iconoCastillo, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(16, -10), new Vector2(42, 42));
        Imagen(Img(iconoCastillo), "icono_castillo", Image.Type.Simple);
        Img(iconoCastillo).preserveAspect = true;

        TextMeshProUGUI nivel = ui.txtNivelCastillo;
        if (nivel != null)
        {
            Reubicar(nivel.rectTransform, castillo);
            Colocar(nivel.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(66, -10), new Vector2(-80, 44));
            Estilo(nivel, fuenteNegrita, 30, Oro, TextAlignmentOptions.MidlineLeft);
        }
        TextMeshProUGUI mejora = ui.txtCosteMejora;
        if (mejora != null)
        {
            Reubicar(mejora.rectTransform, castillo);
            Colocar(mejora.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -60), new Vector2(-32, 34));
            Estilo(mejora, fuenteNormal, 21, Crema, TextAlignmentOptions.Center);
        }
        if (ui.botonMejorarCastillo != null)
        {
            RectTransform b = (RectTransform)ui.botonMejorarCastillo.transform;
            Reubicar(b, castillo);
            Colocar(b, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 16), new Vector2(260, 54));
            Boton(ui.botonMejorarCastillo, "Mejorar castillo", 24);
        }

        // --- Ficha de tropa ---
        RectTransform placaFicha = Hijo(barra, "TM_PlacaFicha");
        ColocarDesde(placaFicha, 1024, 16, 12, 166);
        Imagen(Img(placaFicha), "ui_placa", Image.Type.Sliced);
        RectTransform pista = Hijo(placaFicha, "TM_Pista");
        Estirar(pista, 0);
        Estilo(Tmp(pista), fuenteNormal, 24, CremaTenue, TextAlignmentOptions.Center).text = "Selecciona una tropa para ver su ficha";

        if (ui.panelSeleccion != null)
        {
            RectTransform ficha = (RectTransform)ui.panelSeleccion.transform;
            Reubicar(ficha, barra);
            ColocarDesde(ficha, 1024, 16, 12, 166);
            Orden(ficha, placaFicha.GetSiblingIndex() + 1);
            Imagen(ficha.GetComponent<Image>(), "ui_placa", Image.Type.Sliced);

            RectTransform fondoRetrato = Hijo(ficha, "TM_FondoRetrato");
            Colocar(fondoRetrato, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(18, 0), new Vector2(130, 130));
            Img(fondoRetrato).sprite = null;
            Img(fondoRetrato).color = new Color(0.12f, 0.12f, 0.14f);
            Orden(fondoRetrato, 0);

            if (ui.imgRetratoUnidad != null)
            {
                RectTransform r = ui.imgRetratoUnidad.rectTransform;
                Reubicar(r, ficha);
                Colocar(r, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(22, 0), new Vector2(122, 122));
                Undo.RecordObject(ui.imgRetratoUnidad, "Tema");
                ui.imgRetratoUnidad.preserveAspect = true;
                Orden(r, fondoRetrato.GetSiblingIndex() + 1);
            }

            RectTransform marcoRetrato = Hijo(ficha, "TM_MarcoRetrato");
            Colocar(marcoRetrato, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(14, 0), new Vector2(138, 138));
            Imagen(Img(marcoRetrato), "ui_marco_retrato", Image.Type.Sliced);
            Img(marcoRetrato).fillCenter = false;

            if (ui.txtNombreUnidad != null)
            {
                Colocar(ui.txtNombreUnidad.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(168, -12), new Vector2(-190, 42));
                Estilo(ui.txtNombreUnidad, fuenteNegrita, 32, Oro, TextAlignmentOptions.MidlineLeft);
            }

            // Barra de vida (nueva) y el texto de la vida a su derecha
            RectTransform barraVida = Hijo(ficha, "TM_BarraVida");
            Colocar(barraVida, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(168, -64), new Vector2(320, 22));
            Imagen(Img(barraVida), "ui_barra_fondo", Image.Type.Sliced);
            RectTransform relleno = Hijo(barraVida, "TM_Relleno");
            Estirar(relleno, 3);
            Image imgRelleno = Img(relleno);
            Imagen(imgRelleno, "ui_barra_relleno", Image.Type.Filled);
            imgRelleno.fillMethod = Image.FillMethod.Horizontal;
            imgRelleno.fillOrigin = (int)Image.OriginHorizontal.Left;
            imgRelleno.fillAmount = 1f;

            if (ui.txtVidaUnidad != null)
            {
                Colocar(ui.txtVidaUnidad.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(500, -58), new Vector2(170, 34));
                Estilo(ui.txtVidaUnidad, fuenteNegrita, 22, Crema, TextAlignmentOptions.MidlineLeft);
            }
            if (ui.txtAtaqueUnidad != null)
            {
                Colocar(ui.txtAtaqueUnidad.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(168, -100), new Vector2(380, 36));
                Estilo(ui.txtAtaqueUnidad, fuenteNegrita, 24, Crema, TextAlignmentOptions.MidlineLeft);
            }
            if (ui.botonLicenciar != null)
            {
                RectTransform b = (RectTransform)ui.botonLicenciar.transform;
                Reubicar(b, ficha);
                Colocar(b, new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0), new Vector2(-16, 16), new Vector2(200, 50));
                Boton(ui.botonLicenciar, "Devolver tropa", 22);
            }

            Asignar(ui, "barraVidaUnidad", imgRelleno);
        }
    }

    // ========================================================================
    // VENTANAS DE RECLUTAMIENTO Y CONSTRUCCIÓN
    // ========================================================================
    static void Ventanas(Transform canvas, UIManager ui)
    {
        Transform lenador = Buscar(canvas, "BtnLenador");
        if (lenador != null) Asignar(ui, "botonLeñador", lenador.GetComponent<Button>());

        Ventana(canvas, "PanelReclutamiento", "Castillo", new[] { "BtnLenador", "BtnCaballero", "BtnExpandir" });
        Ventana(canvas, "PanelReclutamientoMinero", "Campamento minero", null);
        Ventana(canvas, "PanelReclutamientoArquero", "Galería de tiro", null);
        Ventana(canvas, "PanelReclutamientoTesorero", "Gremio comercial", null);
        Ventana(canvas, "PanelReclutamientoGladiador", "Coliseo", null);
        Ventana(canvas, "PanelConstruccion", "Construir edificios", null);

        Transform expandir = Buscar(canvas, "BtnExpandir");
        if (expandir != null)
        {
            TextMeshProUGUI t = expandir.GetComponentInChildren<TextMeshProUGUI>(true);
            if (t != null) { Undo.RecordObject(t, "Tema"); t.text = "Construir edificios"; }
        }

        // Botones de construcción: nombre arriba y, debajo, el texto que escribe el UIManager
        BotonConstruccion(ui.botonConstruirCampamento, ui.textoLimiteCampamento, "Campamento minero");
        BotonConstruccion(ui.botonConstruirGaleria, ui.textoLimiteGaleria, "Galería de tiro");
        BotonConstruccion(ui.botonConstruirGremio, ui.textoLimiteGremio, "Gremio comercial");
        BotonConstruccion(ui.botonConstruirColiseo, ui.textoLimiteColiseo, "Coliseo");
    }

    static void Ventana(Transform canvas, string nombre, string titulo, string[] orden)
    {
        RectTransform panel = Buscar(canvas, nombre) as RectTransform;
        if (panel == null) return;

        // Ventana a la derecha, justo encima de la barra inferior
        Colocar(panel, new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0), new Vector2(-24, 214), new Vector2(400, 300));
        Imagen(panel.GetComponent<Image>(), "ui_ventana", Image.Type.Sliced);

        VerticalLayoutGroup v = Comp<VerticalLayoutGroup>(panel.gameObject);
        v.padding = new RectOffset(26, 26, 20, 26);
        v.spacing = 10;
        v.childAlignment = TextAnchor.UpperCenter;
        v.childControlWidth = true;
        v.childControlHeight = true;
        v.childForceExpandWidth = true;
        v.childForceExpandHeight = false;
        ContentSizeFitter ajuste = Comp<ContentSizeFitter>(panel.gameObject);
        ajuste.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        ajuste.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

        RectTransform tit = Hijo(panel, "TM_Titulo");
        Estilo(Tmp(tit), fuenteNegrita, 32, Oro, TextAlignmentOptions.Center).text = titulo;
        Alto(tit, 42);
        RectTransform sep = Hijo(panel, "TM_Separador");
        Imagen(Img(sep), "ui_separador", Image.Type.Sliced);
        Alto(sep, 14);
        Orden(tit, 0);
        Orden(sep, 1);

        // Botones: primero en el orden pedido, "Volver" siempre al final
        List<Button> botones = new List<Button>();
        foreach (Transform h in panel)
        {
            Button b = h.GetComponent<Button>();
            if (b != null) botones.Add(b);
        }
        if (orden != null)
        {
            for (int i = 0; i < orden.Length; i++)
            {
                Transform b = panel.Find(orden[i]);
                if (b != null) Orden(b, 2 + i);
            }
        }
        foreach (Button b in botones)
        {
            bool volver = b.name == "BtnVolver";
            if (volver) Orden(b.transform, -1);
            Alto((RectTransform)b.transform, volver ? 46 : 70);
            Boton(b, volver ? "Volver" : null, volver ? 22 : 22);
        }
    }

    static void BotonConstruccion(Button boton, TextMeshProUGUI info, string nombre)
    {
        if (boton == null) return;
        foreach (TextMeshProUGUI t in boton.GetComponentsInChildren<TextMeshProUGUI>(true))
        {
            if (t == info)
            {
                Colocar(t.rectTransform, Vector2.zero, new Vector2(1, 0.5f), new Vector2(0.5f, 0), new Vector2(0, 6), new Vector2(-20, 0));
                Estilo(t, fuenteNormal, 18, Crema, TextAlignmentOptions.Center);
            }
            else
            {
                Colocar(t.rectTransform, new Vector2(0, 0.5f), Vector2.one, new Vector2(0.5f, 1), new Vector2(0, -4), new Vector2(-20, 0));
                Estilo(t, fuenteNegrita, 23, Crema, TextAlignmentOptions.Center).text = nombre;
            }
        }
    }

    // ========================================================================
    // CANVAS DE PANTALLA: fin de partida y mapa ampliado
    // ========================================================================
    static void Pantalla(Transform canvas)
    {
        // Este Canvas estaba en píxeles constantes: el estandarte de 760 px ocupaba
        // media pantalla en ventanas pequeñas. Con escala por resolución mide lo
        // mismo en proporción que el resto de la interfaz. (El mapa ampliado se
        // coloca en píxeles de pantalla y no depende de esto.)
        CanvasScaler escalador = canvas.GetComponent<CanvasScaler>();
        if (escalador != null)
        {
            Undo.RecordObject(escalador, "Tema");
            escalador.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            escalador.referenceResolution = new Vector2(1920, 1080);
            escalador.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            escalador.matchWidthOrHeight = 0.5f;
        }

        RectTransform fin = Buscar(canvas, "PanelFinJuego") as RectTransform;
        if (fin != null)
        {
            // Velo oscuro a pantalla completa, que además bloquea los clics al juego
            Estirar(fin, 0);
            Image fondo = Img(fin);
            fondo.raycastTarget = true;
            fondo.sprite = null;
            fondo.color = new Color(0f, 0f, 0f, 0.6f);

            // Por encima de todo: de los menús (otro Canvas) y del mapa ampliado (orden 100)
            Canvas propio = Comp<Canvas>(fin.gameObject);
            propio.overrideSorting = true;
            propio.sortingOrder = 200;
            Comp<GraphicRaycaster>(fin.gameObject);
            RectTransform estandarte = Hijo(fin, "TM_Estandarte");
            Colocar(estandarte, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760, 240));
            Imagen(Img(estandarte), "ui_estandarte", Image.Type.Sliced);
            Orden(estandarte, 0);

            TextMeshProUGUI resultado = Buscar(fin, "TextoResultado")?.GetComponent<TextMeshProUGUI>();
            if (resultado != null)
            {
                Colocar(resultado.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(700, 200));
                Estilo(resultado, fuenteNegrita, 96, Oro, TextAlignmentOptions.Center);
                Undo.RecordObject(resultado, "Tema");
                resultado.characterSpacing = 6;
            }
        }

        RectTransform marco = Buscar(canvas, "MarcoMinimapa") as RectTransform;
        if (marco != null)
        {
            Imagen(marco.GetComponent<Image>(), "ui_marco_mapa", Image.Type.Sliced);
            RectTransform mapa = Buscar(marco, "MapaAmpliado") as RectTransform;
            if (mapa != null) Estirar(mapa, 12);
            FondoMapa(marco);
        }
    }

    // ========================================================================
    // AYUDAS
    // ========================================================================
    static Canvas CanvasRaiz(string nombre)
    {
        foreach (Canvas c in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (c.isRootCanvas && c.name == nombre) return c;
        return null;
    }

    // Busca un descendiente por nombre (incluidos los inactivos)
    static Transform Buscar(Transform raiz, string nombre)
    {
        if (raiz == null) return null;
        Queue<Transform> cola = new Queue<Transform>();
        cola.Enqueue(raiz);
        while (cola.Count > 0)
        {
            Transform t = cola.Dequeue();
            if (t != raiz && t.name == nombre) return t;
            foreach (Transform h in t) cola.Enqueue(h);
        }
        return null;
    }

    static TextMeshProUGUI Texto(Transform raiz, string nombre)
    {
        Transform t = Buscar(raiz, nombre);
        return t != null ? t.GetComponent<TextMeshProUGUI>() : null;
    }

    // Hijo directo con ese nombre; si no existe, se crea (con deshacer)
    static RectTransform Hijo(Transform padre, string nombre)
    {
        Transform t = padre.Find(nombre);
        if (t != null) return (RectTransform)t;

        GameObject go = new GameObject(nombre, typeof(RectTransform));
        Undo.RegisterCreatedObjectUndo(go, "Tema");
        go.layer = padre.gameObject.layer;
        go.transform.SetParent(padre, false);
        return (RectTransform)go.transform;
    }

    static T Comp<T>(GameObject go) where T : Component
    {
        T c = go.GetComponent<T>();
        if (c == null) c = Undo.AddComponent<T>(go);
        else Undo.RecordObject(c, "Tema");
        return c;
    }

    static Image Img(RectTransform rt)
    {
        Image img = Comp<Image>(rt.gameObject);
        img.raycastTarget = false;
        return img;
    }

    static TextMeshProUGUI Tmp(RectTransform rt)
    {
        TextMeshProUGUI t = Comp<TextMeshProUGUI>(rt.gameObject);
        t.raycastTarget = false;
        return t;
    }

    // Fondo oscuro bajo la imagen del mapa. La cámara del minimapa deja
    // transparente lo que queda fuera del tablero (el tablero no es cuadrado),
    // y por esas franjas se veía el juego detrás del mapa ampliado.
    static void FondoMapa(RectTransform marco)
    {
        RectTransform fondo = Hijo(marco, "TM_FondoMapa");
        Estirar(fondo, 12);
        Image img = Img(fondo);
        img.sprite = null;
        img.color = new Color(0.10f, 0.11f, 0.12f);
        Orden(fondo, 0);
    }

    static void Orden(Transform t, int indice)
    {
        Undo.RegisterChildrenOrderUndo(t.parent, "Tema");
        if (indice < 0) t.SetAsLastSibling();
        else t.SetSiblingIndex(indice);
    }

    static void Reubicar(Transform t, Transform nuevoPadre)
    {
        if (t.parent != nuevoPadre) Undo.SetTransformParent(t, nuevoPadre, "Tema");
    }

    static void Colocar(RectTransform rt, Vector2 anclaMin, Vector2 anclaMax, Vector2 pivote, Vector2 posicion, Vector2 tamano)
    {
        Undo.RecordObject(rt, "Tema");
        rt.anchorMin = anclaMin;
        rt.anchorMax = anclaMax;
        rt.pivot = pivote;
        rt.anchoredPosition = posicion;
        rt.sizeDelta = tamano;
        rt.localScale = Vector3.one;
        rt.localRotation = Quaternion.identity;
    }

    // Desde la x indicada hasta el borde derecho (menos un margen), anclado abajo
    static void ColocarDesde(RectTransform rt, float x, float margenDerecho, float y, float alto)
    {
        Undo.RecordObject(rt, "Tema");
        rt.anchorMin = new Vector2(0, 0);
        rt.anchorMax = new Vector2(1, 0);
        rt.pivot = new Vector2(0, 0);
        rt.offsetMin = new Vector2(x, y);
        rt.offsetMax = new Vector2(-margenDerecho, y + alto);
        rt.localScale = Vector3.one;
    }

    static void Estirar(RectTransform rt, float margen)
    {
        Undo.RecordObject(rt, "Tema");
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(margen, margen);
        rt.offsetMax = new Vector2(-margen, -margen);
        rt.localScale = Vector3.one;
    }

    static void Alto(RectTransform rt, float alto)
    {
        LayoutElement e = Comp<LayoutElement>(rt.gameObject);
        e.minHeight = alto;
        e.preferredHeight = alto;
    }

    static void Imagen(Image img, string sprite, Image.Type tipo)
    {
        if (img == null) return;
        Undo.RecordObject(img, "Tema");
        Sprite s;
        img.sprite = sprites.TryGetValue(sprite, out s) ? s : null;
        img.type = tipo;
        img.color = Color.white;
        img.pixelsPerUnitMultiplier = 1f;
        if (tipo == Image.Type.Sliced || tipo == Image.Type.Tiled) img.fillCenter = true;
    }

    static TextMeshProUGUI Estilo(TextMeshProUGUI t, TMP_FontAsset fuente, float tamano, Color color, TextAlignmentOptions alineacion)
    {
        if (t == null) return null;
        Undo.RecordObject(t, "Tema");
        t.font = fuente;
        t.fontStyle = FontStyles.Normal;
        t.fontSize = tamano;
        t.enableAutoSizing = true;
        t.fontSizeMax = tamano;
        t.fontSizeMin = Mathf.Max(10f, tamano * 0.6f);
        t.color = color;
        t.alignment = alineacion;
        t.textWrappingMode = TextWrappingModes.Normal;
        t.overflowMode = TextOverflowModes.Overflow;
        t.margin = Vector4.zero;
        return t;
    }

    // Botón de piedra granate con borde dorado; texto crema centrado
    static void Boton(Button b, string texto, float tamano)
    {
        Image img = b.GetComponent<Image>();
        Imagen(img, "ui_boton_normal", Image.Type.Sliced);
        Undo.RecordObject(b, "Tema");
        b.transition = Selectable.Transition.SpriteSwap;
        SpriteState estados = new SpriteState();
        estados.highlightedSprite = sprites["ui_boton_resaltado"];
        estados.pressedSprite = sprites["ui_boton_pulsado"];
        estados.selectedSprite = sprites["ui_boton_normal"];
        estados.disabledSprite = sprites["ui_boton_inactivo"];
        b.spriteState = estados;

        // Todos los textos del botón con el mismo estilo; el texto fijo, en el primero
        TextMeshProUGUI[] textos = b.GetComponentsInChildren<TextMeshProUGUI>(true);
        for (int i = 0; i < textos.Length; i++)
        {
            Estirar(textos[i].rectTransform, 8);
            Estilo(textos[i], fuenteNegrita, tamano, Crema, TextAlignmentOptions.Center);
        }
        if (texto != null && textos.Length > 0) textos[0].text = texto;
    }

    // Asigna un campo serializado del UIManager (con deshacer)
    static void Asignar(UIManager ui, string campo, Object valor)
    {
        SerializedObject so = new SerializedObject(ui);
        SerializedProperty p = so.FindProperty(campo);
        if (p == null) { Debug.LogWarning($"[Tema] UIManager no tiene el campo '{campo}'."); return; }
        p.objectReferenceValue = valor;
        so.ApplyModifiedProperties();
    }
}
