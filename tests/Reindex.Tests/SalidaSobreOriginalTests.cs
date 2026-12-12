namespace Ondine.Reindex.Tests;

/// <summary>
/// La salida de una compresión nunca puede caer sobre un fichero de la tanda.
///
/// <para>
/// El fallo: con «sobrescribir» activo, si el nombre de salida coincidía con el del original (mismo
/// nombre, misma carpeta, mismo contenedor), el motor borraba el original y escribía el comprimido en
/// su sitio. Como la salida y el original eran el mismo fichero, la Papelera no lo recogía: se perdía.
/// </para>
/// <para>
/// Lo que se fija aquí es la comparación que impide eso: por ruta completa y sin distinguir mayúsculas.
/// </para>
/// <para>
/// Y la salida segura cuando el destino ES la carpeta del original: con «borrar el original» se
/// reemplaza con red (temporal, comprobación, retirar, renombrar) y sin él se guarda con otro nombre.
/// Que la cola copie las dos opciones lo vigila <c>ColaDeTrabajosTests.LaCopiaNoSeDejaNingunaOpcion</c>.
/// </para>
/// </summary>
public static class SalidaSobreOriginalTests
{
    public static void Todas()
    {
        Program.Seccion("La salida nunca sustituye un fichero de la tanda");

        LaMismaRutaCuenta();
        SinDistinguirMayusculas();
        UnaCarpetaDistintaNoCuenta();
        OtroFicheroDeLaTandaCuenta();

        Program.Seccion("Misma carpeta de origen y destino: reemplazar con red o guardar con otro nombre");
        ElPropioOriginalSeReemplazaSiSePide();
        ElPropioOriginalSinReemplazoVaConOtroNombre();
        OtroFicheroDeLaTandaSiempreSeSalta();
        UnaSalidaNuevaEsNormal();
        ElNombreLibreNoPisaNada();
        AnalizarConDestinoIgualAlOrigenListaTodo();
    }

    private static void AnalizarConDestinoIgualAlOrigenListaTodo()
    {
        var origen = Path.GetFullPath("serie");
        var sub = Path.Combine(origen, "comprimido");
        Program.Assert(Engine.SeAnalizaEn(origen, origen, origen),
            "con destino igual al origen se listan sus vídeos (antes el análisis salía vacío)");
        Program.Assert(Engine.SeAnalizaEn(origen, origen + Path.DirectorySeparatorChar, origen),
            "una barra final en el destino no cambia nada");
        Program.Assert(Engine.SeAnalizaEn(origen, origen.ToUpperInvariant(), origen),
            "mayúsculas distintas en el destino tampoco");
        Program.Assert(!Engine.SeAnalizaEn(sub, sub, origen),
            "con destino origen/comprimido, lo que hay en él (ya comprimido) no se vuelve a listar");
        Program.Assert(Engine.SeAnalizaEn(origen, sub, origen),
            "con destino origen/comprimido, los vídeos del origen sí");
        Program.Assert(Engine.SeAnalizaEn(origen, "", origen),
            "sin destino no se excluye nada");
    }

    private static void ElPropioOriginalSeReemplazaSiSePide()
    {
        var original = Path.GetFullPath(Path.Combine("carpeta", "pelicula.mkv"));
        Program.Assert(
            Engine.PlanDeSalida(original, original, Lote(original), reemplazar: true) == Engine.PlanDeSalidaSobreOriginal.Reemplazar,
            "con «borrar el original» y la salida sobre el propio original, se reemplaza (con temporal y comprobación)");
    }

    private static void ElPropioOriginalSinReemplazoVaConOtroNombre()
    {
        var original = Path.GetFullPath(Path.Combine("carpeta", "pelicula.mkv"));
        Program.Assert(
            Engine.PlanDeSalida(original, original, Lote(original), reemplazar: false) == Engine.PlanDeSalidaSobreOriginal.OtroNombre,
            "sin borrar el original, el comprimido se guarda con otro nombre y el original no se toca");
    }

    private static void OtroFicheroDeLaTandaSiempreSeSalta()
    {
        var a = Path.GetFullPath(Path.Combine("carpeta", "uno.mkv"));
        var b = Path.GetFullPath(Path.Combine("carpeta", "dos.mkv"));
        foreach (var reemplazar in new[] { false, true })
            Program.Assert(
                Engine.PlanDeSalida(b, a, Lote(a, b), reemplazar) == Engine.PlanDeSalidaSobreOriginal.Saltar,
                $"una salida que cae sobre OTRO original de la tanda se salta siempre (reemplazar={reemplazar})");
    }

    private static void UnaSalidaNuevaEsNormal()
    {
        var original = Path.GetFullPath(Path.Combine("origen", "pelicula.mkv"));
        var salida = Path.GetFullPath(Path.Combine("destino", "pelicula.mkv"));
        Program.Assert(
            Engine.PlanDeSalida(salida, original, Lote(original), reemplazar: true) == Engine.PlanDeSalidaSobreOriginal.Normal,
            "con otra carpeta de destino no cambia nada: se escribe donde toca");
    }

    private static void ElNombreLibreNoPisaNada()
    {
        var ruta = Path.GetFullPath(Path.Combine("carpeta", "pelicula.mkv"));
        var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var primero = Engine.NombreLibre(ruta, usados, _ => false);
        Program.Assert(Path.GetFileName(primero) == "pelicula (compressed).mkv",
            "el primer nombre libre añade «(compressed)» antes de la extensión");
        var segundo = Engine.NombreLibre(ruta, usados, p => string.Equals(p, primero, StringComparison.OrdinalIgnoreCase));
        Program.Assert(Path.GetFileName(segundo) == "pelicula (compressed 2).mkv",
            "si ese ya existe o lo usa otra salida, sigue con «(compressed 2)»");
        Program.Assert(!string.Equals(primero, segundo, StringComparison.OrdinalIgnoreCase),
            "y nunca devuelve el mismo nombre dos veces");
    }

    private static HashSet<string> Lote(params string[] rutas) =>
        new(rutas.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);

    private static void LaMismaRutaCuenta()
    {
        var original = Path.GetFullPath(Path.Combine("carpeta", "pelicula.mkv"));
        Program.Assert(Engine.SalidaEsDelLote(original, Lote(original)),
            "si la salida es el propio original, no se escribe");
    }

    private static void SinDistinguirMayusculas()
    {
        var original = Path.GetFullPath(Path.Combine("carpeta", "Pelicula.MKV"));
        var salida = Path.GetFullPath(Path.Combine("carpeta", "pelicula.mkv"));
        Program.Assert(Engine.SalidaEsDelLote(salida, Lote(original)),
            "y tampoco si solo cambian las mayúsculas: en Windows es el mismo fichero");
    }

    private static void UnaCarpetaDistintaNoCuenta()
    {
        var original = Path.GetFullPath(Path.Combine("origen", "pelicula.mkv"));
        var salida = Path.GetFullPath(Path.Combine("destino", "pelicula.mkv"));
        Program.Assert(!Engine.SalidaEsDelLote(salida, Lote(original)),
            "con el mismo nombre pero en otra carpeta, la salida es un fichero nuevo y se puede escribir");
    }

    private static void OtroFicheroDeLaTandaCuenta()
    {
        var a = Path.GetFullPath(Path.Combine("carpeta", "uno.mkv"));
        var b = Path.GetFullPath(Path.Combine("carpeta", "dos.mkv"));
        Program.Assert(Engine.SalidaEsDelLote(b, Lote(a, b)),
            "y la salida que caería sobre otro fichero de la tanda tampoco se escribe");
    }
}
