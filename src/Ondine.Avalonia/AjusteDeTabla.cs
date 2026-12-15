using Avalonia.Controls;

namespace Ondine.Ava;

/// <summary>Retoques a las tablas (DataGrid) que el propio control no deja hacer por la vía normal.</summary>
internal static class AjusteDeTabla
{
    /// <summary>
    /// Que la barra de scroll de la tabla sea proporcional al contenido.
    ///
    /// <para>
    /// El DataGrid no conoce la altura de lo que no ha dibujado: la estima. Y la estimación de partida es la
    /// altura de la PRIMERA fila medida. En esta tabla la primera fila de cada grupo lleva dentro sus
    /// bandas (cola, analizados, carpeta) y mide ~2,6 veces una fila normal, así que toda la lista se
    /// contaba con esa altura y el pulgar salía mucho más pequeño de lo que tocaba. Si se le da una
    /// estimación ya puesta, no la sustituye por la de la primera fila; a medida que se desplaza la afina
    /// con las filas que va viendo.
    /// </para>
    /// <para>
    /// El miembro es interno del DataGrid y no hay otra forma de darle el valor, así que va por reflexión.
    /// Si en otra versión desaparece, no pasa nada: la barra vuelve a ser la de siempre.
    /// </para>
    /// </summary>
    public static void EstimarFilas(DataGrid tabla, double alto)
    {
        try
        {
            typeof(DataGrid).GetProperty("RowHeightEstimate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Public)
                ?.SetValue(tabla, alto);
        }
        catch { /* sin ajuste: la barra se estima como antes */ }
    }
}
