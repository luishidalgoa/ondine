using System.ComponentModel;
using System.Runtime.CompilerServices;
using Ondine.Localizacion;

namespace Ondine;

/// <summary>Una fila de la lista de vídeos, con notificación de cambios para la UI.</summary>
public sealed class VideoRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void N([CallerMemberName] string? p = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

    private string _estado = "…", _codec = "", _audio = "", _subs = "", _dur = "";

    public string Estado
    {
        get => _estado;
        set
        {
            _estado = value;
            N();
            N(nameof(EstadoMostrado));
            N(nameof(EstadoBrush));
            // Las tres juntas, y no solo el color: una fila que cambia de «Comprimiendo» a
            // «Error» y no avisa de estas se queda con la clase anterior puesta. Todas las
            // filas pasan por aquí -la lista se llena mientras se trabaja-, así que
            // olvidarse de una es un fallo permanente, no un caso raro.
            N(nameof(EstadoEsOk));
            N(nameof(EstadoEsError));
            N(nameof(EstadoEsEnMarcha));
        }
    }

    /// <summary>Ya está en un códec eficiente con bitrate bajo: no merece la pena recomprimirlo.</summary>
    public bool YaComprimido { get; set; }

    private string? _detalle;

    /// <summary>
    /// El por qué del estado, cuando hay uno que contar. Es lo que se enseña al pasar el ratón
    /// por encima de la celda.
    ///
    /// <para>
    /// Existe porque la columna dice «Error» y nada más, y el motivo -que ffmpeg sí da- no
    /// llegaba a ninguna parte. Con doce ficheros fallando, doce «Error» y ninguna pista.
    /// </para>
    /// </summary>
    public string? Detalle
    {
        get => _detalle;
        set { _detalle = value; N(); }
    }

    /// <summary>
    /// Color del estado. Verde = terminado con ahorro · rojo = error · morado = en curso ·
    /// apagado = saltado o pendiente. El texto ya distingue por sí solo, así que el color
    /// solo refuerza (no se depende de él).
    /// </summary>
    public string EstadoBrush => _estado switch
    {
        var s when s.StartsWith('−') || s.StartsWith('-') => "Ok",
        var s when s.StartsWith("Error") || s.StartsWith("error") => "Err",
        var s when s.StartsWith("Comprimiendo") || s.StartsWith("En pausa") => "Live",
        _ => "Muted",
    };
    /// <summary>
    /// El mismo estado, dicho en tres síes o noes.
    ///
    /// <para>
    /// Sale de <see cref="EstadoBrush"/> para que no haya dos tablas de estados: si alguna
    /// vez cambia lo que cuenta como «error», cambia en un sitio.
    /// </para>
    /// <para>
    /// Existen porque las dos interfaces piden lo mismo de forma distinta. WPF comparaba el
    /// texto del color con un <c>DataTrigger</c>; Avalonia no tiene disparadores por dato y
    /// pinta con clases, y una clase se ata a un booleano. Que ninguna sea verdad es una
    /// respuesta válida: lo pendiente y lo saltado se quedan con el color apagado.
    /// </para>
    /// </summary>
    public bool EstadoEsOk => EstadoBrush == "Ok";
    public bool EstadoEsError => EstadoBrush == "Err";
    public bool EstadoEsEnMarcha => EstadoBrush == "Live";

    public string Codec { get => _codec; set { _codec = value; N(); } }
    public string Audio { get => _audio; set { _audio = value; N(); } }
    public string Subs { get => _subs; set { _subs = value; N(); } }
    public string Dur { get => _dur; set { _dur = value; N(); } }

    public string Name { get; init; } = "";
    public string Dir { get; init; } = "";
    public string SizeMB { get; init; } = "";
    public string Path { get; init; } = "";

    // Lo pone la vista de la cola (Trabajos.VistaDeCola) cada vez que cambia la cola o la lista.
    // La fila no decide su grupo: se le asigna.
    private Ondine.Trabajos.GrupoDeVideo _grupo;
    private bool _primeraDeGrupo;
    private int _grupoCuantos, _puestoEnCola;
    private string _tituloGrupo = "";

    private bool _procesando;
    private int _trabajoId;
    private bool _terminada;
    private string? _destinoPath;

    /// <summary>
    /// Ya se comprimió con éxito. La fila se queda en la tabla (con fondo verde) para que se vea qué salió,
    /// aunque el original se haya borrado; se limpia con «Quitar terminados» del menú contextual.
    /// </summary>
    public bool Terminada { get => _terminada; set { _terminada = value; N(); } }

    /// <summary>Dónde quedó el comprimido (null si aún no hay). «Mostrar en la carpeta» apunta a este fichero.</summary>
    public string? DestinoPath { get => _destinoPath; set { _destinoPath = value; N(); } }

    public Ondine.Trabajos.GrupoDeVideo Grupo { get => _grupo; set { _grupo = value; N(); N(nameof(EstadoMostrado)); N(nameof(PuedeMoverse)); N(nameof(BandaDeCola)); N(nameof(BandaDeAnalizados)); } }
    public bool PrimeraDeGrupo { get => _primeraDeGrupo; set { _primeraDeGrupo = value; N(); N(nameof(BandaDeCola)); N(nameof(BandaDeAnalizados)); } }

    private bool _bandaDeCarpeta;
    private string _tituloCarpeta = "";
    /// <summary>Esta fila abre un bloque de carpeta. Solo se pone cuando la tabla tiene más de una carpeta.</summary>
    public bool BandaDeCarpeta { get => _bandaDeCarpeta; set { _bandaDeCarpeta = value; N(); } }
    /// <summary>«carpeta · n vídeos»: lo que dice la banda de carpeta.</summary>
    public string TituloCarpeta { get => _tituloCarpeta; set { _tituloCarpeta = value; N(); } }
    public int GrupoCuantos { get => _grupoCuantos; set { _grupoCuantos = value; N(); } }
    public int PuestoEnCola { get => _puestoEnCola; set { _puestoEnCola = value; N(); } }
    public string TituloGrupo { get => _tituloGrupo; set { _tituloGrupo = value; N(); } }

    /// <summary>Se está comprimiendo ahora mismo (lanzado desde la cola o desde Comprimir).</summary>
    public bool Procesando { get => _procesando; set { _procesando = value; N(); N(nameof(EstadoMostrado)); N(nameof(PuedeMoverse)); } }

    /// <summary>El trabajo de la cola al que pertenece (0 si no está en la cola). Es lo que mueve la columna Orden.</summary>
    public int TrabajoId { get => _trabajoId; set { _trabajoId = value; N(); N(nameof(PuedeMoverse)); } }

    /// <summary>
    /// ¿Se puede cambiar su sitio en la cola con la columna Orden? Solo lo que espera en la cola: lo que se
    /// está comprimiendo ya no se mueve.
    /// </summary>
    public bool PuedeMoverse => _grupo == Ondine.Trabajos.GrupoDeVideo.EnCola && !_procesando && _trabajoId > 0;

    /// <summary>La banda de encabezado del grupo de cola (solo en su primera fila).</summary>
    public bool BandaDeCola => _primeraDeGrupo && _grupo == Ondine.Trabajos.GrupoDeVideo.EnCola;

    /// <summary>La banda de encabezado del grupo de analizados (solo en su primera fila).</summary>
    public bool BandaDeAnalizados => _primeraDeGrupo && _grupo == Ondine.Trabajos.GrupoDeVideo.Analizado;

    /// <summary>
    /// Lo que la columna ESTADO enseña. Mientras se comprime, «Procesando»; si espera en la cola, «En cola»;
    /// si solo está analizado y sin hacer nada, vacío (no «Pendiente»: eso no dice nada). Si ya tiene un
    /// resultado (ya comprimido, error, o ya HEVC), se enseña ese.
    /// </summary>
    public string EstadoMostrado
    {
        get
        {
            // Dentro de una tanda la fila cuenta su propio avance («Comprimiendo 40 %») y, al acabar, su
            // resultado. «Procesando» solo es lo que se dice mientras no hay nada más concreto: si mandara
            // siempre, una fila ya terminada seguía diciendo «Procesando» hasta que acababa TODA la tanda.
            if (_procesando)
                return string.IsNullOrEmpty(_estado) || _estado == "…" || _estado == Textos.Instancia.Pendiente
                    ? Textos.Instancia.MainEstadoProcesando
                    : _estado;
            if (_grupo == Ondine.Trabajos.GrupoDeVideo.EnCola) return Textos.Instancia.MainEstadoEnCola;
            return _estado == Textos.Instancia.Pendiente ? "" : _estado;
        }
    }
    public long Bytes { get; init; }

    // Datos del análisis, para la estimación de ahorro
    public bool Probed { get; set; }

    /// <summary>
    /// El fichero es un marcador de la nube: está en el índice pero no en el disco.
    ///
    /// <para>
    /// Se pregunta una sola vez, al enumerar, aprovechando que ahí ya se leen sus
    /// atributos. Importa porque <b>abrirlo lo descarga entero</b>: sondear con
    /// ffprobe una biblioteca que vive en OneDrive se traía decenas de gigas sin
    /// que nadie lo hubiera pedido.
    /// </para>
    /// </summary>
    public bool EnLaNube { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public int DurationSec { get; set; }
    public int VideoBitrateKbps { get; set; }
    public int AudioBitrateKbps { get; set; }
    public int Channels { get; set; }
    public string AudioCodec { get; set; } = "";
}
