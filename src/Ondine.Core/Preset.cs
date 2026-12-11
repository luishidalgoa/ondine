using System.IO;
using System.Text.Json;
using Ondine.Localizacion;

namespace Ondine;

/// <summary>Una configuración guardada (índices de los controles de la UI).</summary>
public sealed class Preset
{
    /// <summary>
    /// El nombre que se ve en el desplegable y, a la vez, con lo que se guarda el
    /// preset por defecto en <c>Settings.DefaultPreset</c>. En los de fábrica sale
    /// traducido, así que un nombre guardado puede venir del otro idioma: para
    /// compararlo, <see cref="PresetStore.NombreVigente"/>.
    /// </summary>
    public string Name { get; set; } = "";
    public bool Factory { get; set; }
    public string Lang { get; set; } = "spa";
    public int Fmt { get; set; }       // índice de cboFmt
    public int Codec { get; set; }     // índice de cboCodec
    public int Quality { get; set; }   // índice de cboQ
    public int Res { get; set; }       // índice de cboRes
    public int Audio { get; set; }     // índice de cboAud

    /// <summary>
    /// Índice de <c>cboACodec</c>: el códec de audio (0 = «Sin tocar»).
    ///
    /// <para>
    /// Llegó tarde, y se notó. El preset guardaba el CAUDAL pero no el códec, así que aplicar
    /// «Ligero para móvil (720p)» dejaba 128 kbps a la vista y «Sin tocar» en el desplegable de
    /// al lado: dos controles diciendo cosas incompatibles. El motor desempataba en silencio
    /// recodificando, y de ahí salió un E-AC-3 de 224 kbps convertido en AAC de 128 sin que
    /// nadie lo pidiera.
    /// </para>
    /// <para>
    /// Los presets guardados antes de que este campo existiera se siguen leyendo: el JSON no
    /// trae la clave y queda en 0, que es «Sin tocar» — exactamente lo que aquellos presets
    /// tenían a la vista cuando se guardaron.
    /// </para>
    /// </summary>
    public int ACodec { get; set; }

    /// <summary>
    /// Los canales de audio, como índice del desplegable «Canales»: 0 = «Como vengan», 1 = «Bajar a estéreo».
    ///
    /// <para>
    /// Cambiar de preset tiene que dejarlos donde el preset dice. Antes el preset no los guardaba, así que
    /// quien había puesto «Bajar a estéreo» lo arrastraba a todos los demás sin verlo. Los presets guardados
    /// antes de que existiera el campo no traen la clave y quedan en 0, que es lo que ya hacían.
    /// </para>
    /// </summary>
    public int Mezcla { get; set; }

    /// <summary>
    /// Ya no se usa: «analizar subcarpetas» es un ajuste de exploración del usuario
    /// (Preferencias), no parte de la receta de codificación. Se conserva la propiedad
    /// para que los presets guardados con versiones antiguas se sigan leyendo.
    /// </summary>
    [Obsolete("La recursión la manda Preferencias, no el preset.")]
    public bool Recurse { get; set; } = true;

    // El sufijo va como plantilla y no pegado con «+»: hay idiomas que lo pondrían
    // delante del nombre, y con {0} eso se arregla en el texto, no en el código.
    public override string ToString() =>
        Factory ? Name : string.Format(Textos.Instancia.PresetSufijoGuardado, Name);
}

/// <summary>Presets de fábrica + los guardados por el usuario en %AppData%\Ondine\presets.json.</summary>
public static class PresetStore
{
    private static string Dir => DatosDeUsuario.Raiz;
    private static string FilePath => Path.Combine(Dir, "presets.json");

    // La lista se rehace cada vez que se recarga el desplegable, así que los
    // nombres salen siempre en el idioma en curso.
    private static Textos T => Textos.Instancia;

    public static List<Preset> Factory() => new()
    {
        // Ningún preset fija el caudal del audio: Audio = 0 es «Automático» en todos, que conserva la
        // calidad que traía el original (copia la pista si el contenedor la admite; si hay que
        // recodificar, el motor elige 192 kbps en estéreo o 448 en 5.1 y no uno fijo que la baje).
        // Y los canales (Mezcla = 0) vuelven siempre a «Como vengan».
        //
        // ACodec = 0 («Sin tocar») deja que el motor copie. «Compatibilidad» sigue pidiendo AAC: es
        // justo lo que la define. «Solo audio» también: un MP3 se codifica siempre.
        new() { Name = T.PresetEquilibrado,     Factory = true, Fmt = 0, Codec = 0, Quality = 0, Res = 0, Audio = 0, ACodec = 0, Mezcla = 0 },
        new() { Name = T.PresetCompatibilidad,  Factory = true, Fmt = 1, Codec = 1, Quality = 2, Res = 0, Audio = 0, ACodec = 1, Mezcla = 0 },
        new() { Name = T.PresetArchivar,        Factory = true, Fmt = 0, Codec = 2, Quality = 2, Res = 0, Audio = 0, ACodec = 0, Mezcla = 0 },
        new() { Name = T.PresetMovil,           Factory = true, Fmt = 1, Codec = 0, Quality = 0, Res = 2, Audio = 0, ACodec = 0, Mezcla = 0 },
        new() { Name = T.PresetSoloAudio,       Factory = true, Fmt = 3, Codec = 0, Quality = 0, Res = 0, Audio = 0, ACodec = 1, Mezcla = 0 },
    };

    /// <summary>
    /// Todos los nombres con los que se ha guardado alguna vez cada preset de
    /// fábrica, en el mismo orden que <see cref="Factory"/>.
    ///
    /// <para>
    /// Son literales CONGELADOS, no traducciones: no se tocan aunque el nombre
    /// visible cambie, y por eso no salen del catálogo de textos. Su único trabajo
    /// es reconocer un preset que quedó guardado en <c>Settings.DefaultPreset</c>
    /// con la app en el otro idioma (o en una versión anterior), porque ahí lo que
    /// se guarda es el nombre, y un nombre traducido deja de casar. Al cambiar un
    /// nombre visible, el viejo se añade a su fila.
    /// </para>
    /// </summary>
    private static readonly string[][] NombresGuardados =
    [
        ["Equilibrado (HEVC)",                 "Balanced (HEVC)"],
        ["Máxima compatibilidad (MP4/H.264)",  "Maximum compatibility (MP4/H.264)"],
        ["Archivar (AV1, alta calidad)",       "Archive (AV1, high quality)"],
        ["Ligero para móvil (720p)",           "Light for mobile (720p)"],
        ["Solo audio (MP3)",                   "Audio only (MP3)"],
    ];

    /// <summary>
    /// El nombre que tiene HOY un preset guardado en los ajustes: si viene de otro
    /// idioma, su equivalente actual; si no se reconoce (preset del usuario, que lo
    /// nombró él), el mismo que entró.
    /// </summary>
    public static string NombreVigente(string? guardado)
    {
        if (string.IsNullOrEmpty(guardado)) return "";
        var fabrica = Factory();
        for (var i = 0; i < NombresGuardados.Length && i < fabrica.Count; i++)
            if (Array.IndexOf(NombresGuardados[i], guardado) >= 0)
                return fabrica[i].Name;
        return guardado;
    }

    public static List<Preset> LoadUser()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<Preset>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    public static void SaveUser(List<Preset> user)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(user, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
