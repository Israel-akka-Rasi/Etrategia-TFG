using UnityEngine;

// ============================================================================
// COLOR DE EQUIPO
// Con más de dos bandos, o con un agente jugando en el lado rojo, varias
// facciones usan los mismos modelos. Este tinte las distingue a simple vista.
// Solo es visual: no afecta a la simulación ni a lo que observa el agente.
//
// Se tiñe con un MaterialPropertyBlock, que no crea copias de los materiales
// (las unidades se crean y destruyen a cientos durante el entrenamiento).
// ============================================================================
public static class ColorEquipo
{
    // 0 azul · 1 rojo · 2 verde · 3 amarillo
    static readonly Color[] colores =
    {
        new Color(0.45f, 0.65f, 1.00f),
        new Color(1.00f, 0.45f, 0.40f),
        new Color(0.50f, 0.95f, 0.50f),
        new Color(1.00f, 0.90f, 0.40f),
    };

    static readonly int idBaseColor = Shader.PropertyToID("_BaseColor"); // URP
    static readonly int idColor = Shader.PropertyToID("_Color");         // Built-in

    public static Color De(int equipo)
    {
        if (equipo < 0) return Color.white;
        return colores[equipo % colores.Length];
    }

    public static void Aplicar(GameObject objeto, int equipo)
    {
        if (objeto == null) return;

        Color c = De(equipo);
        MaterialPropertyBlock bloque = new MaterialPropertyBlock();

        foreach (Renderer r in objeto.GetComponentsInChildren<Renderer>(true))
        {
            // Las barras de vida y los indicadores de interfaz no se tiñen
            if (r is SpriteRenderer || r is LineRenderer) continue;

            r.GetPropertyBlock(bloque);
            bloque.SetColor(idBaseColor, c);
            bloque.SetColor(idColor, c);
            r.SetPropertyBlock(bloque);
        }
    }
}
