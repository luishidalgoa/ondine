namespace Ondine;

/// <summary>Opciones de compresión. Espejo de los parámetros del motor original.</summary>
public sealed class EncodeOptions
{
    public string? Output { get; set; }
    public string Container { get; set; } = "mkv";   // mkv | mp4 | webm
    public string VideoCodec { get; set; } = "hevc"; // hevc | h264 | av1
    public bool AudioOnly { get; set; }              // extraer solo el audio (sin vídeo)
    public string AudioFormat { get; set; } = "mp3"; // mp3 | m4a | flac | opus (cuando AudioOnly)
    public string Lang { get; set; } = "spa";
    public List<string> KeepLangs { get; set; } = new();   // vacío = preferido + eng
    public List<string>? SubLangs { get; set; }            // null = todos
    public bool NoSubs { get; set; }
    public int Quality { get; set; }        // 0 = automático
    public int MaxHeight { get; set; }      // 0 = sin reescalar
    public int AudioBitrate { get; set; }   // 0 = copiar audio original
    /// <summary>
    /// Bitrate de video objetivo, en kbps. Cero = calidad constante, que es el modo de
    /// siempre.
    ///
    /// <para>
    /// Manda sobre <see cref="Quality"/> cuando se pone, y NO se combinan: con las dos
    /// puestas ffmpeg no obedece a ninguna. Lo decide <c>ArgumentosDeBitrate</c>.
    /// </para>
    /// </summary>
    public int BitrateVideoKbps { get; set; }

    /// <summary>
    /// Tamano al que se quiere llegar, en bytes. Cero = sin objetivo.
    ///
    /// <para>
    /// Es POR FICHERO, no por lote: cada uno dura distinto, asi que el bitrate que hace
    /// falta lo deriva el motor cuando ya sabe la duracion. Por eso esto no se puede
    /// convertir a <see cref="BitrateVideoKbps"/> desde la pantalla.
    /// </para>
    /// </summary>
    public long TamanoObjetivoBytes { get; set; }

    /// <summary>
    /// Cuanto se esmera el codificador. Lo que habia antes de que esto se pudiera elegir es
    /// <see cref="Objetivo.Velocidad.Equilibrado"/>, que es el valor por defecto: quien no
    /// toque nada sigue obteniendo lo de siempre.
    /// </summary>
    public Objetivo.Velocidad Velocidad { get; set; } = Objetivo.Velocidad.Equilibrado;

    /// <summary>
    /// El codificador por su nombre («libx265», «hevc_nvenc»…), «software» para el mejor de
    /// software, o vacío para que lo elija la app con el ajuste de Preferencias.
    ///
    /// <para>
    /// Aparte de la calidad y del códec: el códec es QUÉ formato sale (HEVC, AV1) y esto es CON
    /// QUÉ se hace. Existe porque no es lo mismo: en una GTX 1050 Ti, NVENC a calidad alta deja
    /// un fichero MÁS GRANDE que el original y x265 lo baja al 19 % con la misma calidad
    /// aparente. Hasta ahora, para elegir eso había que apagar la aceleración entera.
    /// </para>
    /// </summary>
    public string Codificador { get; set; } = "";

    // Lo que antes eran estáticos de Engine. Viven aquí para que un trabajo encolado se lleve
    // los suyos: cambiar Preferencias después no cambia lo que ya está en la cola.
    /// <summary>Si se puede usar la aceleración por hardware (la GPU) para codificar.</summary>
    public bool AllowHardware { get; set; } = true;
    /// <summary>La aceleración de la decodificación: «auto», un nombre (cuda, qsv…) o «ninguna».</summary>
    public string AceleracionPedida { get; set; } = Objetivo.AceleracionDeVideo.Auto;
    /// <summary>El codificador que pide Preferencias, por su nombre. Vacío = que decida la app.</summary>
    public string CodificadorPedido { get; set; } = "";
    /// <summary>Margen de disco que hay que dejar libre: si el destino baja de aquí, la tanda se pausa. Por defecto 200 MB.</summary>
    public long MinFreeBytes { get; set; } = 200L * 1024 * 1024;

    /// <summary>
    /// Que hacer con el audio. Por defecto <see cref="Audio.AudioElegido.Copiar"/>, que es
    /// lo que la app venia haciendo cuando no se pedia un bitrate.
    /// </summary>
    public Audio.AudioElegido AudioCodec { get; set; } = Audio.AudioElegido.Copiar;

    /// <summary>
    /// Que hacer con los canales. Por defecto sin tocar, que es lo que la app venia
    /// haciendo. Bajar a estereo IMPIDE copiar la pista: mezclar es rehacer los bytes.
    /// </summary>
    public Audio.Mezcla AudioMezcla { get; set; } = Audio.Mezcla.SinTocar;

    public bool Force { get; set; }
    public bool DryRun { get; set; }

    /// <summary>
    /// El comprimido sustituye al original cuando la salida cae en el MISMO fichero (misma carpeta,
    /// mismo nombre, mismo contenedor). La pone la interfaz a partir de «borrar el original tras
    /// comprimir», sin casilla propia: pedir borrar el original y comprimir sobre él es lo mismo.
    ///
    /// <para>
    /// Nunca se escribe sobre el original: el comprimido se hace a un temporal al lado, se comprueba
    /// (se lee, tiene vídeo, la duración y las pistas de audio cuadran) y SOLO ENTONCES se retira el
    /// original y se renombra el temporal. Si algo falla, el original queda como estaba.
    /// </para>
    /// <para>No se aplica a Recortes (tramo, nombre propio) ni a «solo audio».</para>
    /// </summary>
    public bool ReemplazarOriginal { get; set; }

    /// <summary>Con <see cref="ReemplazarOriginal"/>: retirar el original de forma definitiva en vez de a la Papelera.</summary>
    public bool ReemplazoDefinitivo { get; set; }
    public RenameRule? NameRule { get; set; }   // renombrado del archivo de salida (estilo PowerRename)

    // ── Recortes ──
    // Un tramo del original en vez del fichero entero. Se pide aquí, en las MISMAS opciones,
    // para que recortar herede tal cual el mapeo de pistas, los idiomas, los subtítulos y el
    // nombrado de la compresión: nada de una segunda ruta de codificación que mantener.
    public double? Desde { get; set; }          // null = desde el principio
    public double? Duracion { get; set; }       // null = hasta el final
    public string? NombreSalida { get; set; }   // sin extensión; null = el del original
}
