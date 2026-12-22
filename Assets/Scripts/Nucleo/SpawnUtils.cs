using UnityEngine;

// Utilidad compartida para spawnear tropas con una pequeña variación de posición.
// Vive en un solo sitio para no duplicar este código en BaseMilitar y EdificioReclutamiento.
public static class SpawnUtils
{
    // 'equipo' (opcional): bando al que pertenece la tropa. Los prefabs traen
    // fijado el suyo (aliados 0, enemigos 1); con la arena un mismo prefab
    // puede servir a cualquier bando, así que el castillo que recluta lo indica.
    // Se asigna antes de su Start, que es cuando la tropa busca su castillo.
    public static GameObject SpawnConDesplazamiento(GameObject prefab, Transform puntoSpawn, float distanciaDespeje = 1.0f, int equipo = -1)
    {
        if (prefab == null || puntoSpawn == null) return null;

        Vector3 variacion = new Vector3(Random.Range(-0.8f, 0.8f), 0, Random.Range(-0.8f, 0.8f));
        Vector3 posicionFinal = puntoSpawn.position + variacion;

        GameObject nuevaTropa = Object.Instantiate(prefab, posicionFinal, Quaternion.identity);

        Tropa datosTropa = nuevaTropa.GetComponent<Tropa>();
        if (datosTropa != null && equipo >= 0 && datosTropa.equipo != equipo)
        {
            datosTropa.equipo = equipo;
            ColorEquipo.Aplicar(nuevaTropa, equipo); // otro bando con el mismo modelo
        }

        // La tropa nace dentro del contenedor dinámico de SU partida (la del punto
        // de spawn), para poder borrarla al reiniciar ese episodio sin tocar otros.
        AreaPartida area = AreaPartida.Resolver(puntoSpawn);
        if (area != null) area.Adoptar(nuevaTropa);

        Tropa scriptTropa = nuevaTropa.GetComponent<Tropa>();
        if (scriptTropa != null)
        {
            Vector3 puntoDespeje = puntoSpawn.position + (puntoSpawn.forward * distanciaDespeje) + (variacion * 0.5f);
            scriptTropa.OrdenarMovimiento(puntoDespeje);
        }

        return nuevaTropa;
    }
}