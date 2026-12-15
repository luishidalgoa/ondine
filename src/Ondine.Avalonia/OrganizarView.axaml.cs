using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ondine.Localizacion;
using Ondine.Reindex;
using Ondine.Rutas;
using Ondine.Peliculas;
using Path = System.IO.Path;
using Visual = Avalonia.Visual;


namespace Ondine.Ava;

/// <summary>Tarjeta de catálogo de la pantalla de inicio.</summary>
public sealed class CatalogoCard
{
    public required CatalogoGuardado Cat { get; init; }
    public bool Seleccionado { get; init; }
    public bool NoSeleccionado => !Seleccionado;

    /// <summary>
    /// Un pincel del tema. Esta clase no es un control, asi que no tiene el TryFindResource
    /// de la vista: se pregunta a la aplicacion.
    /// </summary>
    private static IBrush DelTema(string clave) =>
        Avalonia.Application.Current is { } app && app.TryFindResource(clave, out var v) && v is IBrush b
            ? b : Brushes.Gray;
    public IBrush Fondo => DelTema(Seleccionado ? "Accent900" : "Surface");
    public IBrush Borde => DelTema(Seleccionado ? "Accent700" : "Divider");
}

/// <summary>
/// Página «Organizar»: identifica los ficheros de una carpeta contra un catálogo y propone
/// el nombre canónico. La inteligencia vive en <see cref="ReindexEngine"/>; aquí solo se
/// orquesta y se pinta.
/// </summary>
public partial class OrganizarView : UserControl
{
    // ─────────────────────────── lo que la interfaz presta ───────────────────────────

    /// <summary>La ventana que nos aloja. En WPF era <c>Window.GetWindow(this)</c>.</summary>
    private Window? Ventana => TopLevel.GetTopLevel(this) as Window;

    /// <summary>
    /// Un pincel del tema por su nombre. En WPF era <c>FindResource</c>, que lanza si no
    /// está; aquí se pregunta y se cae a gris — lo que se pierde es el color de una
    /// insignia, no la pantalla.
    /// </summary>
    private IBrush Pincel(string clave) =>
        this.TryFindResource(clave, out var v) && v is IBrush b ? b : Brushes.Gray;

    private static object? RecursoDeLaApp(string clave) =>
        Avalonia.Application.Current is { } app && app.TryFindResource(clave, out var v) ? v : null;

    private ControlTheme? TemaDe(string clave) =>
        this.TryFindResource(clave, out var v) ? v as ControlTheme : null;

    /// <summary>
    /// La vista de la tabla: lo que filtra y ordena sin tocar la colección de abajo.
    ///
    /// <para>
    /// En WPF esto era <c>CollectionViewSource.GetDefaultView(_filas)</c>, que en Avalonia
    /// <b>no existe</b>. El equivalente es <c>DataGridCollectionView</c>, con una diferencia
    /// que importa: allí la vista se sacaba de la colección y el DataGrid la encontraba solo;
    /// aquí <b>hay que dársela como ItemsSource</b>, y si se le da la colección a pelo el
    /// filtro no se aplica y no hay ningún error.
    /// </para>
    /// </summary>
    private DataGridCollectionView _vista = null!;


    private readonly ObservableCollection<OrganizarRow> _filas = new();

    /// <summary>
    /// El catálogo que hay abierto ahora mismo, para quien lo necesite desde
    /// fuera. Lo pide la pantalla de complementos: sin él puede enseñar la lista
    /// de una fuente, pero no decir qué de eso te falta -que es su gracia-.
    /// </summary>
    public Reindex.ReindexCatalog? CatalogoAbierto => _catalogoCargado;

    /// <summary>
    /// La RUTA del catálogo abierto. El objeto del catálogo no la lleva dentro, y
    /// hace falta para poder recordar cosas por catálogo —la lista de la que sale
    /// lo que un complemento coteja, sin ir más lejos—.
    /// </summary>
    public string RutaCatalogoAbierto => _catalogoElegido?.Ruta ?? "";

    /// <summary>Lo ya resuelto de la carpeta, por lo mismo: de ahí sale qué está cubierto.</summary>
    public IReadOnlyList<Reindex.ReindexResolution> LoQueHay =>
        _filas.Select(f => f.Res).ToList();
    private bool _ordenManual;   // hay un orden por cabecera activo (oculta las bandas de temporada)
    private readonly List<CatalogoGuardado> _catalogos = new();
    private CatalogoGuardado? _catalogoElegido;
    private bool _sincronizandoModo;   // evita re-analizar mientras se pone el modo al cargar catálogo
    private ReindexCatalog? _catalogoCargado;

    // Huella del fichero del catálogo cuando se leyó: si cambia, el JSON se ha editado.
    private string _firmaCatalogo = "";
    private LibraryTemplate _plantilla = new();
    private Dictionary<string, ReindexOverride> _decisiones = new();

    /// <summary>Los ficheros apartados para mirar con calma. Vive en disco entre sesiones.</summary>
    private ColaRevision _revision = new();
    private LoteJournal? _ultimoLote;
    private string[] _ficheros = Array.Empty<string>();

    // Lo que hay en disco ANTES de apartar temporadas, las carpetas de las que sale y las
    // temporadas que se han desmarcado. _ficheros es siempre lo que se va a analizar.
    private string[] _ficherosTodos = Array.Empty<string>();
    private List<string> _raices = new();
    private readonly HashSet<string> _temporadasApartadas = new(StringComparer.OrdinalIgnoreCase);
    private string _claveDeCarga = "";
    private bool _pintandoTemporadas;
    private bool _sincronizandoVinculadas;
    private bool _cargando;

    /// <summary>El desplegable del tipo se esta colocando solo: no es una elección.</summary>
    private bool _cargandoTipo;

    /// <summary>Se avisa al anfitrión para que lo escriba en el registro compartido.</summary>
    public event Action<string>? Log;

    /// <summary>
    /// «Llévate este fichero a Recortes». Lo pide la fila y lo resuelve la ventana: esta
    /// página no sabe que existe una pestaña, y así sigue sin saberlo.
    /// </summary>
    public event Action<string, bool>? AbrirEnRecortes;

    private readonly PasosVisual _pasos;

    public OrganizarView()
    {
        // InitializeComponent y NO AvaloniaXamlLoader.Load, que es lo que usan las demas
        // pantallas de este puerto. La diferencia importa y cuesta verla: Load monta el arbol
        // pero NO rellena los campos de los elementos con nombre; el InitializeComponent que
        // genera Avalonia hace las dos cosas. Con Load, esta pantalla revienta en la primera
        // linea que toca un control —y el error es un NullReference sin mas, que no dice que
        // el problema sea el arranque—.
        //
        // Aqui hace falta porque son mas de cien referencias por nombre; las pantallas
        // pequenas van con FindControl y les da igual.
        InitializeComponent();

        // LA VISTA, QUE NUNCA SE CREABA. El comentario de _vista lo explicaba entero -«hay
        // que dársela como ItemsSource, y si se le da la colección a pelo el filtro no se
        // aplica y no hay ningún error»- y aquí se le daba la colección a pelo. El campo se
        // quedó en null!, así que «Analizar» reventaba con un nulo que el catch de arriba
        // presentaba como «el análisis falló», y con él caían los chips de filtro, el
        // buscador, el orden por cabecera y las bandas de temporada.
        _vista = new DataGridCollectionView(_filas);
        tabla.ItemsSource = _vista;
        AjusteDeTabla.EstimarFilas(tabla, 36);   // sus filas de temporada llevan banda dentro
        listaCatalogos.ItemsSource = new ObservableCollection<CatalogoCard>();

        txtPlantilla.Text = LibraryTemplate.PatronPorDefecto;

        btnCarpeta.Click += async (_, _) => await ElegirCarpeta();
        btnImportar.Click += async (_, _) => await ImportarCatalogo();
        btnCatalogos.Click += async (_, _) => await ImportarCatalogo();
        btnExplorar.Click += (_, _) => AbrirExplorador();
        btnFormato.Click += (_, _) => AbrirEspecificacion();
        btnEjemplo.Click += async (_, _) => await GuardarEjemplo();
        btnPrompt.Click += async (_, _) => await AbrirGeneradorDePrompt();
        btnVolver.Click += (_, _) => VolverAlInicio();
        btnSimular.Click += (_, _) => Simular();
        btnSimularGrande.Click += (_, _) => Simular();
        btnAplicar.Click += (_, _) => PedirConfirmacion();
        btnPartirSegmentos.Click += OnPartirSegmentos;
        btnQueFalta.Click += async (_, _) =>
        {
            if (_catalogoCargado == null || _filas.Count == 0) return;
            await new Faltantes(_catalogoCargado, _filas.Select(f => f.Res).ToList()).ShowDialog(Ventana!);
        };
        btnReordenar.Click += async (_, _) => await Reordenar();
        btnDeshacer.Click += (_, _) => DeshacerUltimoLote();
        btnDeshacerBanda.Click += (_, _) => DeshacerUltimoLote();
        btnMemoria.Click += async (_, _) => await AbrirMemoria();
        btnAceptarVerdes.Click += (_, _) => AceptarVerdes();
        btnConfirmarEspeciales.Click += (_, _) => FiltrarSolo(ReindexEstado.Especial);
        listaMarcas.ItemsSource = LibraryTemplate.Marcas;

        btnConfCancelar.Click += (_, _) => overlayConfirmar.IsVisible = false;
        btnConfAceptar.Click += (_, _) => { overlayConfirmar.IsVisible = false; Aplicar(); };

        txtCarpeta.LostFocus += (_, _) => RevisarCarpeta();
        txtCarpeta.KeyDown += (_, e) => { if (e.Key == Key.Enter) RevisarCarpeta(); };
        txtPlantilla.LostFocus += (_, _) => CambiarPlantilla();
        txtPlantilla.KeyDown += (_, e) => { if (e.Key == Key.Enter) CambiarPlantilla(); };
        // La vista previa se refresca mientras escribes, no al confirmar: es lo que hace que
        // se entienda qué produce cada marca.
        txtPlantilla.TextChanged += (_, _) => RefrescarVistaPrevia();

        vistaPeliculas.PidenOtraCarpeta += () => btnCarpeta.RaiseEvent(
            new RoutedEventArgs(Button.ClickEvent));
        vistaPeliculas.PidenAnalizar += AnalizarPeliculas;

        btnVolverPelis.Click += (_, _) => VolverAlInicio();
        btnAplicarPelis.Click += (_, _) => AplicarPeliculas();
        btnDeshacerPelis.Click += (_, _) => DeshacerPeliculas();
        btnIdentificar.Click += async (_, _) => await IdentificarPeliculas();

        foreach (var chip in new[] { chipColocan, chipRenombran, chipMirar, chipQuietas })
        {
            chip.IsCheckedChanged += (_, _) => FiltrarPeliculas();
        }

        chkVinculadas.IsCheckedChanged += (_, _) =>
        {
            if (_sincronizandoVinculadas || _catalogoElegido == null) return;
            ReindexStore.GuardarTodasVinculadas(_catalogoElegido.Ruta, chkVinculadas.IsChecked == true);
            RevisarCarpeta();   // cambian las carpetas de las que se lee: se vuelve a contar
        };
        btnTemporadasTodas.Click += (_, _) => PonerTemporadas(todas: true);
        btnTemporadasNinguna.Click += (_, _) => PonerTemporadas(todas: false);

        cboTipo.SelectionChanged += async (_, _) =>
        {
            // Al cargar la carpeta el desplegable se coloca solo; eso no es una
            // eleccion del usuario y no debe reescribir lo guardado.
            if (_cargandoTipo) return;
            var carpeta = txtCarpeta.Text?.Trim() ?? "";
            if (carpeta.Length > 0) ReindexStore.GuardarTipoDeCarpeta(carpeta, TipoActual());

            // Al inicio, no a la revisión: la tabla que hubiera es de la OTRA
            // biblioteca, y enseñarla al cambiar de tipo es enseñar algo que no es
            // de lo que estás mirando.
            MostrarInicio();
        };
        cboSerie.SelectionChanged += (_, _) => ElegirCatalogo(cboSerie.SelectedItem as CatalogoGuardado);
        cboModo.SelectionChanged += async (_, _) =>
        {
            if (_sincronizandoModo || _catalogoElegido == null) return;
            ReindexStore.GuardarModo(_catalogoElegido.Ruta,
                ModoActual() == ModoPrioridad.NumeroPorTemporada ? "numero" : "auto");
            // Cambiar el modo re-identifica al momento si ya hay análisis en pantalla.
            if (_catalogoCargado != null && _ficheros.Length > 0) Simular();
        };
        cboNumeracion.SelectionChanged += (_, _) =>
        {
            if (_sincronizandoModo || _catalogoElegido == null) return;
            ReindexStore.GuardarNumeracion(_catalogoElegido.Ruta, NumeracionActual());
            // Igual que el modo: cambiarla re-identifica al momento si ya hay análisis.
            if (_catalogoCargado != null && _ficheros.Length > 0) Simular();
        };
        // Ctrl+Z deshace el último envío a la papelera de la app (p. ej. la copia repetida borrada).
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Z
                && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                DeshacerBorrado();
                e.Handled = true;
            }
        };

        foreach (var chip in new[] { chipLimpios, chipCorregidos, chipEspeciales, chipConflictos, chipErrores, chipDudas })
        {
            chip.IsCheckedChanged += (_, _) => AplicarFiltro();
        }

        txtBuscarTabla.TextChanged += (_, _) => AplicarFiltro();
        txtBuscarTabla.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { txtBuscarTabla.Text = ""; tabla.Focus(); e.Handled = true; }
        };
        // Ctrl+K desde cualquier punto de la página: el estándar de «buscar aquí dentro»
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control &&
                vistaRevision.IsVisible)
            {
                txtBuscarTabla.Focus();
                txtBuscarTabla.SelectAll();
                e.Handled = true;
            }
        };

        // Menú contextual: se resuelve la fila bajo el puntero y se selecciona, para que
        // no quede duda de sobre cuál se va a actuar. Fuera de una fila no se abre: un menú
        // que aparece sobre el vacío y actúa sobre «lo último seleccionado» es una trampa.
        tabla.ContextRequested += async (_, e) =>
        {
            // Con la tecla Menú no hay puntero al que preguntar: WPF lo indica poniendo la
            // posición en negativo, y entonces manda la fila seleccionada. Sin esto el menú
            // quedaría muerto para quien no use el ratón.
            // De donde sale la fila: en Avalonia el evento dice QUIEN lo pidio —el propio
            // control si fue con el teclado, o lo que hubiera bajo el raton— asi que no hace
            // falta preguntarle al raton por su cuenta como en WPF. Sobre la fila, la fila;
            // sobre cualquier otro sitio de la tabla, la que estuviera elegida.
            var r = Ascender<DataGridRow>(e.Source as Visual)?.DataContext as OrganizarRow
                    ?? tabla.SelectedItem as OrganizarRow;
            if (r == null) { e.Handled = true; return; }
            _filaDelMenu = r;
            tabla.SelectedItem = r;
            miReproducir.IsEnabled = File.Exists(r.RutaActual);
            miRecortar.IsEnabled = miReproducir.IsEnabled;
            miUbicacion.IsEnabled = miReproducir.IsEnabled;
            // El mismo sitio sirve para apartar y para desapartar: el rótulo dice cuál de
            // las dos toca ahora, así no hay que recordar el estado de la fila.
            miRevisar.Header = r.Apartada
                ? Textos.Instancia.OrganizarQuitarDeLaCola
                : Textos.Instancia.OrganizarAnadirALaCola;

            // Se puede corregir cualquier fila, esté como esté: lo único que hace falta es un
            // catálogo cargado y que no se haya renombrado ya. El rótulo dice si hay historias
            // que repartir, que es lo que permite decir «este fichero es solo la b y la c».
            int historias = r.Res.Episodio?.TitulosSalida.Count ?? 0;
            miElegirEpisodio.IsEnabled = _catalogoCargado != null && !r.Aplicado;
            miElegirEpisodio.Header = historias > 1
                ? string.Format(Textos.Instancia.OrganizarElegirEpisodioHistoriasN, historias)
                : Textos.Instancia.OrganizarElegirOtroEpisodio;
            miDejarComoEsta.IsEnabled = !r.Aplicado;
            miAnadirHistoria.IsEnabled = _catalogoCargado != null && !r.Aplicado && r.Res.Episodio != null;
            miQuitarHistorias.IsEnabled = r.Tambien.Count > 0;
            miQuitarHistorias.Header = r.Tambien.Count > 0
                ? string.Format(Textos.Instancia.OrganizarQuitarHistoriasN, r.Tambien.Count)
                : Textos.Instancia.OrganizarQuitarHistorias;
        };
        // Cada orden del menú actúa sobre la fila que se pulsó AL ABRIRLO, no sobre «la que
        // esté seleccionada ahora». En Linux la selección se puede perder entre abrir el menú
        // y pulsar una opción -el clic derecho sobre una fila ya elegida la desmarcaba, y
        // sobre una sin elegir la selección llegaba tarde-, y entonces la orden se encontraba
        // sin fila y no hacía NADA, sin un aviso: solo funcionaba con la fila ya desplegada.
        // Se vuelve a seleccionar por si la orden llama a algo que la lee de la tabla.
        OrganizarRow? FilaDelMenu()
        {
            var f = _filaDelMenu ?? tabla.SelectedItem as OrganizarRow;
            if (f != null && !ReferenceEquals(tabla.SelectedItem, f)) tabla.SelectedItem = f;
            return f;
        }

        miElegirEpisodio.Click += (_, _) => { FilaDelMenu(); OnElegirAMano(tabla, new RoutedEventArgs()); };
        miDejarComoEsta.Click += (_, _) => { FilaDelMenu(); OnDejarComoEsta(tabla, new RoutedEventArgs()); };
        miAnadirHistoria.Click += async (_, _) => { FilaDelMenu(); await AnadirHistoriaDeOtroEpisodio(); };
        miQuitarHistorias.Click += async (_, _) =>
        {
            if (FilaDelMenu() is not { } f) return;
            f.QuitarHistorias();
            ActualizarContadores();
            Escribir(string.Format(Textos.Instancia.OrganizarLogEpisodioNormal, f.Original));
        };
        miReproducir.Click += async (_, _) => await ReproducirFila(FilaDelMenu());
        miRecortar.Click += (_, _) =>
        {
            if (FilaDelMenu() is { } f && File.Exists(f.RutaActual))
                AbrirEnRecortes?.Invoke(f.RutaActual, false);
        };
        miUbicacion.Click += (_, _) => AbrirUbicacion(FilaDelMenu());
        miRevisar.Click += (_, _) => AlternarApartada(FilaDelMenu());
        btnCola.IsCheckedChanged += (_, _) => PintarCola();
        btnVaciarCola.Click += async (_, _) => await VaciarCola();

        tabla.KeyDown += OnTablaKeyDown;
        // Arrastrar para marcar varias filas de una pasada. En WPF eran los eventos
        // «Preview», que aqui no existen: se pide la fase de tunel con AddHandler.
        //
        // Y AQUI ESTABA ESCRITO Y NO HECHO: estas dos lineas usaban el evento normal, que es
        // burbuja, asi que el DataGrid se quedaba la pulsacion para hacer su propia seleccion
        // antes de que llegara. La tabla va en SelectionMode=Single, o sea que marcar varias
        // filas arrastrando -que es lo unico que da seleccion multiple en esta pantalla- no
        // arrancaba nunca. La tercera, la de soltar, si estaba bien.
        tabla.AddHandler(InputElement.PointerPressedEvent, OnTablaClic, RoutingStrategies.Tunnel);
        tabla.AddHandler(InputElement.PointerMovedEvent, OnTablaArrastre, RoutingStrategies.Tunnel);
        tabla.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _pintando = null,
                         RoutingStrategies.Tunnel);
        tabla.PointerExited += (_, _) => _pintando = null;

        // Con la ventana estrecha, el rótulo de la sección se recortaba a un par de puntos
        // suspensivos, que queda peor que no estar: los botones de al lado ya dicen de qué
        // va la columna. Por debajo de ese ancho se retira entero.
        //
        // El umbral sale de la cuenta real, no a ojo: el panel de catálogos ocupa la mitad
        // de la página, los tres botones piden unos 330 px y el rótulo necesita ~140 para
        // leerse entero. Media página ≥ 470 ⇒ página ≥ 990.
        SizeChanged += (_, _) =>
            lblTituloCatalogos.IsVisible = Bounds.Width >= 990;

        // Las tres etapas de la identificación, en el panel de ficheros. Son las fases
        // REALES del trabajo, no decorado: cada una se enciende cuando su fase corre.
        _pasos = new PasosVisual(
            Textos.Instancia.OrganizarPaso1,
            Textos.Instancia.OrganizarPaso2,
            Textos.Instancia.OrganizarPaso3);
        panelEtapas.Children.Add(_pasos.Raiz);
        zonaEspera.Children.Add(_espera);

        Loaded += (_, _) =>
        {
            if (!_cargando) Recargar();

            // Al VOLVER a la app (alt-tab desde el Explorador, por ejemplo) se relee la
            // lista de catálogos: si borraste o moviste un JSON fuera, la tarjeta se va
            // sola en vez de quedarse enseñando algo que ya no existe. Solo en la pantalla
            // de inicio — en plena revisión no se le mueve el suelo a nadie.
            if (Ventana is { } w)
                w.Activated += (_, _) =>
                {
                    if (vistaInicio.IsVisible && !_cargando)
                    {
                        CargarCatalogos();
                        RelerCatalogoSiHaCambiado();
                    }
                };
        };
    }

    // ─────────────────────────── arranque ───────────────────────────

    private void Recargar()
    {
        _cargando = true;
        try
        {
            _decisiones = ReindexStore.CargarDecisiones();
            _revision = ReindexStore.CargarRevision();
            CargarCatalogos();
            RefrescarUltimoLote();
        }
        finally { _cargando = false; }
        ActualizarEstado();
        RefrescarVistaPrevia();
    }

    private void CargarCatalogos()
    {
        _catalogos.Clear();
        _catalogos.AddRange(ReindexStore.ListarCatalogos());

        cboSerie.ItemsSource = null;
        cboSerie.ItemsSource = _catalogos;

        if (_catalogoElegido != null)
            _catalogoElegido = _catalogos.FirstOrDefault(c => c.Ruta == _catalogoElegido.Ruta);

        // La de la última vez antes que «la primera de la lista»: con dos catálogos, arrancar
        // siempre en el alfabéticamente primero significa elegir a mano en cada arranque.
        if (_catalogoElegido == null)
        {
            var ultima = ReindexStore.CargarUltimoCatalogo();
            _catalogoElegido = _catalogos.FirstOrDefault(c => c.Ruta == ultima);
        }
        _catalogoElegido ??= _catalogos.FirstOrDefault();

        // Al arrancar con el último catálogo, pre-rellena su carpeta reciente (no pasa por
        // ElegirCatalogo, así que hay que hacerlo aquí también).
        if (_catalogoElegido != null && string.IsNullOrWhiteSpace(txtCarpeta.Text))
        {
            var cs = ReindexStore.CargarCarpetasDeCatalogo(_catalogoElegido.Ruta);
            if (cs.Count > 0)
            {
                txtCarpeta.Text = cs[0];
                // Contar los ficheros SE DIFIERE: al arrancar, recorrer cientos de ficheros en
                // OneDrive es un viaje de red por carpeta y dejaría la ventana en blanco. Se
                // pinta primero y se cuenta en cuanto la interfaz está libre.
                Dispatcher.UIThread.Post(new Action(RevisarCarpeta),
                    DispatcherPriority.Background);
            }
        }

        cboSerie.SelectedItem = _catalogoElegido;
        panelSinCatalogos.IsVisible = _catalogos.Count == 0;
        PintarTarjetas();
        CargarCatalogoElegido();
        ActualizarVinculo();
    }

    private void PintarTarjetas()
    {
        listaCatalogos.ItemsSource = _catalogos
            .Select(c => new CatalogoCard { Cat = c, Seleccionado = c.Ruta == _catalogoElegido?.Ruta })
            .ToList();
    }

    /// <summary>El modo de prioridad elegido para este catálogo (el motor lo usa en Resolve).</summary>
    private ModoPrioridad ModoActual() =>
        cboModo.SelectedIndex == 1 ? ModoPrioridad.NumeroPorTemporada : ModoPrioridad.Automatico;

    /// <summary>Cómo numeran los ficheros de este catálogo, según lo que haya dicho el usuario.</summary>
    private NumeracionFicheros NumeracionActual() => cboNumeracion.SelectedIndex switch
    {
        1 => NumeracionFicheros.PorTemporada,
        2 => NumeracionFicheros.Continua,
        _ => NumeracionFicheros.Automatica,
    };

    private static int IndiceDeNumeracion(NumeracionFicheros n) => n switch
    {
        NumeracionFicheros.PorTemporada => 1,
        NumeracionFicheros.Continua => 2,
        _ => 0,
    };

    private void CargarCatalogoElegido()
    {
        _catalogoCargado = null;
        if (_catalogoElegido == null) return;
        // El modo es propiedad del catálogo: se restaura el suyo sin disparar un re-análisis.
        _sincronizandoModo = true;
        cboModo.SelectedIndex = ReindexStore.CargarModo(_catalogoElegido.Ruta) == "numero" ? 1 : 0;
        cboNumeracion.SelectedIndex = IndiceDeNumeracion(ReindexStore.CargarNumeracion(_catalogoElegido.Ruta));
        _sincronizandoModo = false;
        // La huella se toma ANTES de leer: si el fichero cambia mientras se lee, la siguiente
        // comprobación lo verá distinto y lo vuelve a leer, en vez de darlo por bueno.
        _firmaCatalogo = ReindexStore.FirmaDelFichero(_catalogoElegido.Ruta);
        try { _catalogoCargado = ReindexCatalog.Load(_catalogoElegido.Ruta); }
        catch (Exception ex) { Aviso(string.Format(Textos.Instancia.OrganizarNoSeLeyoCatalogo, ex.Message)); }
    }

    /// <summary>
    /// Vuelve a leer el catálogo elegido si su fichero ha cambiado desde que se cargó.
    ///
    /// <para>
    /// Antes el catálogo se leía al ELEGIRLO y no se volvía a leer nunca: editar el JSON con la
    /// app abierta no servía hasta reimportarlo, y «Analizar» seguía con la versión vieja. Ahora
    /// se mira la huella del fichero antes de analizar y al volver a la ventana, y solo se relee
    /// si cambió.
    /// </para>
    /// <para>
    /// No usa <see cref="CargarCatalogos"/> para refrescar la lista: ese cae en silencio al primer
    /// catálogo cuando el elegido ya no está, y aquí no se quiere cambiar de serie a escondidas.
    /// </para>
    /// </summary>
    private void RelerCatalogoSiHaCambiado()
    {
        if (_catalogoElegido is null) return;

        var ruta = _catalogoElegido.Ruta;
        if (ReindexStore.FirmaDelFichero(ruta) == _firmaCatalogo) return;

        _catalogos.Clear();
        _catalogos.AddRange(ReindexStore.ListarCatalogos());
        cboSerie.ItemsSource = null;
        cboSerie.ItemsSource = _catalogos;
        PintarTarjetas();
        _catalogoElegido = _catalogos.FirstOrDefault(c => c.Ruta == ruta);

        // Ya no se lee (JSON a medias, fichero borrado): no se analiza con la versión vieja.
        if (_catalogoElegido is null)
        {
            _catalogoCargado = null;
            _firmaCatalogo = "";
            if (File.Exists(ruta))
                try { ReindexCatalog.Load(ruta); }
                catch (Exception ex) { Aviso(string.Format(Textos.Instancia.OrganizarNoSeLeyoCatalogo, ex.Message)); }
            ActualizarEstado();
            return;
        }

        cboSerie.SelectedItem = _catalogoElegido;
        CargarCatalogoElegido();
        ActualizarEstado();
        Escribir(string.Format(Textos.Instancia.OrganizarLogCatalogoRelido,
                               _catalogoElegido.Serie, _catalogoElegido.Episodios));
    }

    private void ElegirCatalogo(CatalogoGuardado? cat)
    {
        if (cat == null || cat.Ruta == _catalogoElegido?.Ruta) return;
        _catalogoElegido = cat;
        ReindexStore.GuardarUltimoCatalogo(cat.Ruta);
        // Al CAMBIAR de catálogo se pone su carpeta vinculada, aunque el campo ya tuviera una:
        // esa era la del catálogo anterior y aquí ya no pinta nada. Antes solo se rellenaba si
        // el campo estaba vacío, así que en la práctica no se veía nunca.
        var carpetas = ReindexStore.CargarCarpetasDeCatalogo(cat.Ruta);
        cboSerie.SelectedItem = cat;
        PintarTarjetas();
        CargarCatalogoElegido();
        // La carpeta se pone DESPUÉS de cargar el catálogo y con su escaneo: si solo se escribe
        // el texto, «Analizar» se queda apagado — lo que lo habilita es la cuenta de ficheros.
        if (carpetas.Count > 0) PonerCarpeta(carpetas[0]);
        ActualizarEstado();
        ActualizarVinculo();
        RefrescarVistaPrevia();
    }

    /// <summary>
    /// Deja a la vista si la carpeta del campo está vinculada al catálogo elegido. Sin esto, el
    /// vínculo es invisible: no hay forma de saber si la próxima vez vendrá sola.
    /// </summary>
    private void ActualizarVinculo()
    {
        if (lblVinculo == null) return;
        var carpeta = txtCarpeta.Text?.Trim() ?? "";
        if (_catalogoElegido == null || carpeta.Length == 0)
        {
            lblVinculo.Text = "";
            return;
        }
        var vinculadas = ReindexStore.CargarCarpetasDeCatalogo(_catalogoElegido.Ruta);
        bool esta = vinculadas.Any(c => string.Equals(c, carpeta, StringComparison.OrdinalIgnoreCase));
        lblVinculo.Text = esta
            ? string.Format(Textos.Instancia.OrganizarVinculada, _catalogoElegido.Serie)
            : vinculadas.Count > 0
                ? string.Format(Textos.Instancia.OrganizarSinVincularConOtras,
                                _catalogoElegido.Serie, vinculadas.Count)
                : Textos.Instancia.OrganizarSinVincular;
    }

    /// <summary>
    /// Menú de las carpetas vinculadas a este catálogo: saltar a una, vincular la actual o
    /// quitarla. El vínculo se guardaba solo al analizar y no se podía ni ver ni tocar.
    /// </summary>
    private async void OnVinculos(object sender, RoutedEventArgs e)
    {
        if (_catalogoElegido == null)
        {
            await Aviso(Textos.Instancia.OrganizarVinculosSinCatalogo);
            return;
        }
        var actual = txtCarpeta.Text?.Trim() ?? "";
        var vinculadas = ReindexStore.CargarCarpetasDeCatalogo(_catalogoElegido.Ruta);
        var menu = new ContextMenu();

        menu.Items.Add(new MenuItem
        {
            Header = string.Format(Textos.Instancia.OrganizarVinculosCabecera, _catalogoElegido.Serie),
            IsEnabled = false,
        });
        if (vinculadas.Count == 0)
            menu.Items.Add(new MenuItem
            { Header = Textos.Instancia.OrganizarVinculosNinguna, IsEnabled = false });
        foreach (var c in vinculadas)
        {
            var destino = c;
            var it = new MenuItem
            {
                Header = destino,
                IsChecked = string.Equals(destino, actual, StringComparison.OrdinalIgnoreCase),
                // En WPF la entrada de menu se marcaba sola con IsCheckable; aqui se le
                // pone el icono del visto a mano cuando toca.
                Icon = null,
            };
            it.Click += (_, _) => PonerCarpeta(destino);
            menu.Items.Add(it);
        }

        menu.Items.Add(new Separator());
        bool yaEsta = vinculadas.Any(c => string.Equals(c, actual, StringComparison.OrdinalIgnoreCase));
        if (actual.Length > 0 && !yaEsta)
        {
            var add = new MenuItem { Header = Textos.Instancia.OrganizarVincularActual };
            add.Click += (_, _) =>
            {
                ReindexStore.GuardarCarpetaDeCatalogo(_catalogoElegido.Ruta, actual);
                Escribir(string.Format(Textos.Instancia.OrganizarLogCarpetaVinculada,
                                       _catalogoElegido.Serie, actual));
                ActualizarVinculo();
            };
            menu.Items.Add(add);
        }
        if (yaEsta)
        {
            var quitar = new MenuItem { Header = Textos.Instancia.OrganizarQuitarVinculo };
            quitar.Click += (_, _) =>
            {
                ReindexStore.OlvidarCarpetaDeCatalogo(_catalogoElegido.Ruta, actual);
                Escribir(string.Format(Textos.Instancia.OrganizarLogVinculoQuitado, actual));
                ActualizarVinculo();
            };
            menu.Items.Add(quitar);
        }
        if (actual.Length == 0)
            menu.Items.Add(new MenuItem
            { Header = Textos.Instancia.OrganizarVincularSinCarpeta, IsEnabled = false });

        menu.PlacementTarget = btnVinculos;
        menu.Open(this);
    }

    private void OnUsarCatalogo(object sender, RoutedEventArgs e)
    {
        if (sender is Control fe && fe.Tag is string ruta)
            ElegirCatalogo(_catalogos.FirstOrDefault(c => c.Ruta == ruta));
    }

    /// <summary>Abre la carpeta del JSON del catálogo con el fichero seleccionado.</summary>
    private void OnUbicacionCatalogo(object sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string ruta) AbrirCarpetaDe(ruta);
    }

    private async void OnCopiarRutaCatalogo(object sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not string ruta) return;
        try { await CopiarAlPortapapeles(ruta); Escribir(Textos.Instancia.MainRutaCopiada); }
        catch { /* el portapapeles puede estar cogido por otra app; no es grave */ }
    }

    /// <summary>
    /// Saca un catálogo de la app. Se pregunta antes porque no hay «deshacer» para esto, y se
    /// dice de dónde salió: si el JSON original sigue en su sitio, volver a importarlo es
    /// trivial, y saberlo cambia por completo lo que cuesta decir que sí.
    /// </summary>
    private async void OnQuitarCatalogo(object sender, RoutedEventArgs e)
    {
        if (sender is not Control fe || fe.Tag is not string ruta) return;

        var cat = _catalogos.FirstOrDefault(c => c.Ruta == ruta);
        if (cat == null) return;

        // La copia interna SÍ se borra (es de la app); el JSON del usuario, nunca. El aviso
        // dice la verdad de cada caso — antes prometía «NO se borra» y con las copias legadas
        // eso era mentira.
        var deDonde = string.Format(cat.EsCopiaInterna
            ? Textos.Instancia.OrganizarQuitarCatalogoInterno
            : Textos.Instancia.OrganizarQuitarCatalogoExterno, cat.Ruta);

        if (!await Dialogo.Confirmar(Ventana, Textos.Instancia.OrganizarQuitarCatalogoTitulo,
                string.Format(Textos.Instancia.OrganizarQuitarCatalogoPregunta, cat.Serie, deDonde))) return;

        if (ReindexStore.BorrarCatalogo(ruta))
        {
            Escribir(string.Format(Textos.Instancia.OrganizarLogCatalogoQuitado, cat.Serie));
            if (_catalogoElegido?.Ruta == ruta) _catalogoElegido = null;
            Recargar();
        }
        else await Aviso(Textos.Instancia.OrganizarCatalogoYaNoEstaba);
    }

    // ─────────────────────────── carpeta ───────────────────────────

    private async Task ElegirCarpeta()
    {
        var elegida = await Selector.CarpetaAsync(Ventana, Textos.Instancia.OrganizarCarpeta,
                                                  txtCarpeta.Text);
        if (elegida is null) return;

        txtCarpeta.Text = elegida;
        RevisarCarpeta();
    }

    /// <summary>
    /// Pone una carpeta en el campo Y la cuenta. Escribir solo el texto no basta: lo que habilita
    /// «Analizar» es la cuenta de ficheros, así que una carpeta puesta por la app —la vinculada al
    /// catálogo, o la elegida en el menú de vínculos— dejaba el botón apagado y la pantalla
    /// diciendo «Elige una carpeta para empezar» con la carpeta delante.
    /// </summary>
    private void PonerCarpeta(string ruta)
    {
        txtCarpeta.Text = ruta;
        RevisarCarpeta();
    }

    /// <summary>
    /// Apunta la vista a una carpeta desde fuera y la revisa, como si la hubieras
    /// escrito tú. Lo usa la entrega de los complementos: traer unos ficheros y
    /// dejar a quien los trajo buscando dónde han caído es dejar el trabajo a
    /// medias justo en el paso que costaba.
    /// </summary>
    public void ApuntarA(string carpeta)
    {
        txtCarpeta.Text = carpeta;
        RevisarCarpeta();
    }

    /// <summary>
    /// Añade a la revisión activa los ficheros entregados por un complemento sin
    /// recorrer ni resolver de nuevo toda la biblioteca.
    /// </summary>
    public async Task<bool> IncorporarDescargadosAsync(IReadOnlyList<string> rutas)
    {
        if (_fase != Fase.Revision || TipoActual() != TipoDeBiblioteca.Serie ||
            _catalogoCargado is null || _filas.Count == 0)
            return false;

        var conocidas = _filas.Select(f => f.RutaActual)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nuevas = rutas
            .Where(File.Exists)
            .Where(r => Engine.VideoExtensions.Contains(Path.GetExtension(r),
                StringComparer.OrdinalIgnoreCase))
            .Where(r => !conocidas.Contains(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Una ruta que ya estaba cargada se considera atendida, sin duplicarla
        // ni volver a ofrecer «Analizar».
        if (nuevas.Count == 0) return true;

        var catalogo = _catalogoCargado;
        var decisiones = _decisiones;
        var modo = ModoActual();
        var numeracion = NumeracionActual();
        var señales = await Task.Run(() => nuevas
            .AsParallel()
            .AsOrdered()
            .Select(f => SignalExtractor.Extract(
                f,
                new DirectoryInfo(Path.GetDirectoryName(f)!).Name,
                TituloCompanero.Leer(f),
                duracion: FichaDeWindows.Duracion(f)))
            .ToList());
        var resoluciones = await Task.Run(() =>
            ReindexEngine.Resolve(señales, catalogo, decisiones, modo, numeracion: numeracion));

        foreach (var r in resoluciones)
        {
            var fila = new OrganizarRow(r, catalogo, _plantilla,
                LibraryScan.Etiqueta(LibraryScan.Grupo(LibraryScan.RaizDe(_raices, r.Archivo.Path), r.Archivo.Path)));
            if (_revision.Tiene(fila.RutaActual)) fila.Apartada = true;
            _filas.Add(fila);
        }

        _ficheros = _ficheros.Concat(nuevas)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        RecalcularSeparadores();
        ActualizarContadores();
        Escribir(string.Format(Textos.Instancia.OrganizarLogIncorporados,
                               nuevas.Count, catalogo.Serie));
        return true;
    }

    /// <summary>El tipo elegido ahora mismo en el desplegable.</summary>
    private TipoDeBiblioteca TipoActual() =>
        cboTipo.SelectedIndex == 1 ? TipoDeBiblioteca.Pelicula : TipoDeBiblioteca.Serie;

    /// <summary>
    /// Coloca el desplegable con el tipo recordado de esa carpeta.
    ///
    /// <para>
    /// Y vuelve al INICIO, no solo repinta. Elegir carpeta invalida lo que hubiera en
    /// la tabla, así que quedarse en la fase de repaso pintaba el repaso de la
    /// biblioteca recién elegida <b>con la tabla de la anterior, o vacía</b>. Se veía
    /// poco tiempo en una carpeta local y bastante en una de OneDrive, porque entre
    /// esto y el arreglo del final va el recorrido del disco, que con ficheros en la
    /// nube tarda: ahí es donde salían «cosas raras al elegir carpeta».
    /// </para>
    /// <para>
    /// Trae de vuelta lo que se eligió para esta carpeta. Sin esto habría que
    /// decirle en cada análisis que la carpeta de pelis es de pelis, que es la
    /// clase de pregunta repetida que la app ya se ahorra con el catálogo.
    /// </para>
    /// </summary>
    private void CargarTipoDeCarpeta(string carpeta)
    {
        _cargandoTipo = true;
        cboTipo.SelectedIndex = ReindexStore.TipoDeCarpeta(carpeta) == TipoDeBiblioteca.Pelicula ? 1 : 0;
        _cargandoTipo = false;
        MostrarInicio();
    }

    /// <summary>En qué punto del recorrido está la pantalla.</summary>
    private enum Fase
    {
        /// <summary>Antes de analizar.</summary>
        Inicio,

        /// <summary>Con la simulación delante, decidiendo.</summary>
        Revision,
    }

    private Fase _fase = Fase.Inicio;

    /// <summary>
    /// Quién se ve. <b>Dos ejes y un solo dueño</b>: el tipo de biblioteca y la fase.
    ///
    /// <para>
    /// Antes esto estaba repartido y se pagó: <c>MostrarInicio</c> ponía la vista de
    /// series a la vista sin mirar el tipo, así que elegir carpeta en modo Películas
    /// pintaba media pantalla de series ENCIMA de la de películas. Con las seis
    /// piezas decididas aquí, en una sola pasada, no hay forma de que dos queden
    /// visibles a la vez.
    /// </para>
    /// <para>
    /// No se esconden trozos sueltos: se cambia de pantalla. La primera versión
    /// ocultaba el desplegable de serie y la plantilla, y dejaba a la vista el
    /// panel de catálogos, «Partir en segmentos» y «Ordenar por temporadas» —
    /// cosas que a una película no le aplican. Una pantalla llena de huecos
    /// enseña a desconfiar de lo que queda.
    /// </para>
    /// </summary>
    private void AplicarTipo()
    {
        var esSerie = TipoActual() == TipoDeBiblioteca.Serie;
        var revisando = _fase == Fase.Revision;

        panelSerie.IsVisible = Ver(esSerie);
        panelPlantilla.IsVisible = Ver(esSerie);
        filaAcciones.IsVisible = Ver(esSerie);

        vistaInicio.IsVisible = Ver(esSerie && !revisando);
        vistaRevision.IsVisible = Ver(esSerie && revisando);
        filaChips.IsVisible = Ver(esSerie && revisando);

        vistaPeliculas.IsVisible = Ver(!esSerie && !revisando);
        vistaRevisionPelis.IsVisible = Ver(!esSerie && revisando);
        filaChipsPelis.IsVisible = Ver(!esSerie && revisando);
        filaAccionesPelis.IsVisible = Ver(!esSerie && revisando);

        if (!esSerie && !revisando) vistaPeliculas.Poner(CarpetaActual(), _ficheros);
    }

    /// <summary>
    /// En WPF esto convertía a Visibility; aquí IsVisible ya es booleano, así que el
    /// ayudante se queda por no tocar los cincuenta sitios que lo llaman — y porque leerse
    /// «Ver(hay)» sigue diciendo más que un booleano suelto.
    /// </summary>
    private static bool Ver(bool si) => si;

    private string CarpetaActual() => txtCarpeta.Text?.Trim() ?? "";

    /// <summary>
    /// Cuenta los vídeos de la carpeta Y DE SUS SUBCARPETAS. No lee metadatos: eso es «Simular».
    ///
    /// El recorrido baja porque así está montada una biblioteca: se apunta a la carpeta de la
    /// serie y las temporadas cuelgan dentro. Quedándose en el primer nivel, una serie entera
    /// se veía como «no hay vídeos».
    /// </summary>
    private void RevisarCarpeta()
    {
        var carpeta = txtCarpeta.Text?.Trim() ?? "";
        CargarTipoDeCarpeta(carpeta);
        _ficheros = Array.Empty<string>();
        _ficherosTodos = Array.Empty<string>();

        bool esSerie = TipoActual() != TipoDeBiblioteca.Pelicula;
        SincronizarVinculadas();
        _raices = RaicesActuales();

        // Otra carpeta u otro catálogo es otra biblioteca: lo que se hubiera desmarcado de la
        // anterior no tiene por qué valer aquí, y dejarlo apartaría temporadas sin que se vea.
        var clave = string.Join("|", _raices) + "#" + _catalogoElegido?.Ruta;
        if (clave != _claveDeCarga) { _temporadasApartadas.Clear(); _claveDeCarga = clave; }

        try { _ficherosTodos = LibraryScan.Escanear(_raices, Engine.VideoExtensions); }
        catch (Exception ex) { Aviso(string.Format(Textos.Instancia.OrganizarNoSeLeyoCarpeta, ex.Message)); }

        // Apartar temporadas solo tiene sentido en una serie: una carpeta de películas no
        // tiene temporadas, y esconder ficheros ahí sería esconder películas.
        if (!esSerie) _temporadasApartadas.Clear();
        _ficheros = LibraryScan.SinTemporadas(_raices, _ficherosTodos, _temporadasApartadas);

        if (!esSerie) vistaPeliculas.Poner(carpeta, _ficheros);

        PintarTemporadas(esSerie);
        PonerRotuloDeFicheros(carpeta);

        // Volver a elegir carpeta invalida lo que hubiera en la tabla
        MostrarInicio();
        ActualizarEstado();
        ActualizarVinculo();
    }

    /// <summary>
    /// De qué carpetas se lee ahora. Con «todas las vinculadas» marcada: las vinculadas a este
    /// catálogo que existan, más la que se ve en el campo. Si no, solo la del campo, tal cual
    /// se escribió.
    /// </summary>
    private List<string> RaicesActuales()
    {
        var actual = txtCarpeta.Text?.Trim() ?? "";
        if (TipoActual() == TipoDeBiblioteca.Pelicula || _catalogoElegido == null
            || !ReindexStore.CargarTodasVinculadas(_catalogoElegido.Ruta))
            return [actual];

        var vinculadas = ReindexStore.CargarCarpetasDeCatalogo(_catalogoElegido.Ruta).Where(Directory.Exists);
        if (vinculadas.Count() < 2) return [actual];

        // La que se ve va primero: es la «principal» para todo lo que necesite una sola.
        return LibraryScan.NormalizarRaices(new[] { actual }.Concat(vinculadas));
    }

    /// <summary>
    /// La casilla refleja lo guardado para este catálogo y solo se ve cuando hay algo que
    /// sumar: dos o más carpetas vinculadas, en una serie.
    /// </summary>
    private void SincronizarVinculadas()
    {
        int vinculadas = _catalogoElegido == null
            ? 0 : ReindexStore.CargarCarpetasDeCatalogo(_catalogoElegido.Ruta).Count;

        _sincronizandoVinculadas = true;
        try
        {
            chkVinculadas.IsVisible = vinculadas >= 2 && TipoActual() != TipoDeBiblioteca.Pelicula;
            chkVinculadas.IsChecked = _catalogoElegido != null
                && ReindexStore.CargarTodasVinculadas(_catalogoElegido.Ruta);
        }
        finally { _sincronizandoVinculadas = false; }
    }

    /// <summary>El rótulo de «cuántos ficheros hay», con lo que se va a analizar si se ha apartado algo.</summary>
    private void PonerRotuloDeFicheros(string carpeta)
    {
        int carpetas = _ficheros.Select(f => LibraryScan.Grupo(LibraryScan.RaizDe(_raices, f), f)).Distinct().Count();

        var texto = _ficheros.Length switch
        {
            0 when _ficherosTodos.Length > 0 => Textos.Instancia.OrganizarSinVideos,
            0 when !Directory.Exists(carpeta) => Textos.Instancia.OrganizarElegirCarpeta,
            0 => Textos.Instancia.OrganizarSinVideos,
            1 => string.Format(Textos.Instancia.OrganizarUnFichero, carpeta),
            // Varias ubicaciones: decir cuántas confirma que se han sumado todas.
            _ when _raices.Count > 1 => string.Format(Textos.Instancia.OrganizarFicherosEnUbicaciones,
                                                      _ficheros.Length, carpetas, _raices.Count),
            // Decir en cuántas carpetas están confirma que el recorrido ha bajado: si sale «1»
            // sobre una serie con temporadas, se sabe al momento que se apuntó demasiado adentro.
            _ when carpetas > 1 => string.Format(Textos.Instancia.OrganizarFicherosEnCarpetas,
                                                 _ficheros.Length, carpetas, carpeta),
            _ => string.Format(Textos.Instancia.OrganizarFicherosEn, _ficheros.Length, carpeta),
        };

        if (_ficheros.Length != _ficherosTodos.Length)
            texto += "\n" + string.Format(Textos.Instancia.OrganizarFicherosElegidos,
                                          _ficheros.Length, _ficherosTodos.Length);
        lblFicheros.Text = texto;
    }

    /// <summary>Una ficha por temporada, con cuántos ficheros trae. Marcada = se analiza.</summary>
    private void PintarTemporadas(bool esSerie)
    {
        var temporadas = esSerie ? LibraryScan.Temporadas(_raices, _ficherosTodos) : [];

        _pintandoTemporadas = true;
        try
        {
            chipsTemporadas.Children.Clear();
            panelTemporadas.IsVisible = temporadas.Count >= 2;
            if (temporadas.Count < 2) return;

            var tema = TemaDe("FiltroChip");
            foreach (var (grupo, cuenta) in temporadas)
            {
                var chip = new ToggleButton
                {
                    Content = $"{LibraryScan.Etiqueta(grupo)} ({cuenta})",
                    IsChecked = !_temporadasApartadas.Contains(grupo),
                    Margin = new Avalonia.Thickness(0, 0, 6, 6),
                    Tag = grupo,
                };
                if (tema != null) chip.Theme = tema;
                chip.IsCheckedChanged += (_, _) =>
                {
                    if (_pintandoTemporadas) return;
                    if (chip.IsChecked == true) _temporadasApartadas.Remove(grupo);
                    else _temporadasApartadas.Add(grupo);
                    AplicarTemporadas();
                };
                chipsTemporadas.Children.Add(chip);
            }
        }
        finally { _pintandoTemporadas = false; }
    }

    /// <summary>Marca o desmarca todas las temporadas de una vez.</summary>
    private void PonerTemporadas(bool todas)
    {
        _temporadasApartadas.Clear();
        if (!todas)
            foreach (var (grupo, _) in LibraryScan.Temporadas(_raices, _ficherosTodos))
                _temporadasApartadas.Add(grupo);

        _pintandoTemporadas = true;
        try
        {
            foreach (var chip in chipsTemporadas.Children.OfType<ToggleButton>())
                chip.IsChecked = todas;
        }
        finally { _pintandoTemporadas = false; }
        AplicarTemporadas();
    }

    /// <summary>Recalcula qué se va a analizar tras marcar o desmarcar una temporada.</summary>
    private void AplicarTemporadas()
    {
        _ficheros = LibraryScan.SinTemporadas(_raices, _ficherosTodos, _temporadasApartadas);
        PonerRotuloDeFicheros(CarpetaActual());
        ActualizarEstado();
    }

    private void CambiarPlantilla()
    {
        var nueva = new LibraryTemplate(txtPlantilla.Text);
        if (nueva.Patron == _plantilla.Patron) return;
        _plantilla = nueva;
        txtPlantilla.Text = nueva.Patron;

        // La plantilla cambia el nombre propuesto de cada fila ya calculada
        foreach (var f in _filas) f.Recalcular();
        ActualizarContadores();
        RefrescarVistaPrevia();
    }

    /// <summary>Inserta la marca donde esté el cursor, no al final: se está editando un patrón.</summary>
    private void OnInsertarMarca(object sender, RoutedEventArgs e)
    {
        if (sender is not Control fe || fe.Tag is not string marca) return;

        int pos = txtPlantilla.SelectionStart;
        var largo = Math.Abs(txtPlantilla.SelectionEnd - txtPlantilla.SelectionStart);
        txtPlantilla.Text = (txtPlantilla.Text ?? "").Remove(pos, largo).Insert(pos, marca);
        txtPlantilla.SelectionStart = pos + marca.Length;

        btnMarcas.IsChecked = false;
        txtPlantilla.Focus();
        CambiarPlantilla();
    }

    /// <summary>
    /// Enseña cómo queda la plantilla con un episodio DE VERDAD del catálogo elegido. Con un
    /// ejemplo inventado no se ve el problema de siempre: que el título real trae dos puntos,
    /// interrogaciones o tres segmentos encadenados.
    /// </summary>
    private void RefrescarVistaPrevia()
    {
        if (lblVistaPrevia == null) return;

        var ejemplo = _catalogoCargado?.Episodios.FirstOrDefault(x => x.TitulosSalida.Count > 0)
                      ?? _catalogoCargado?.Episodios.FirstOrDefault();

        if (_catalogoCargado == null || ejemplo == null)
        {
            lblVistaPrevia.Text = Textos.Instancia.OrganizarVistaPreviaSinCatalogo;
            return;
        }

        var muestra = _filas.FirstOrDefault()?.Res.Archivo ?? SignalExtractor.Extract("ejemplo.mkv", "");
        var nombre = new LibraryTemplate(txtPlantilla.Text).Render(_catalogoCargado, ejemplo, muestra);
        lblVistaPrevia.Text = nombre == null
            ? Textos.Instancia.OrganizarVistaPreviaSinNombre
            : Textos.Instancia.OrganizarVistaPreviaQuedaria + nombre;

        // El «Quedaría:» se corta casi siempre —estos títulos son larguísimos— así que el
        // ejemplo entero va también al globo, que es donde cabe entero.
        var globo = nombre == null
            ? Textos.Instancia.OrganizarPlantillaAyuda
            : Textos.Instancia.OrganizarPlantillaAyuda + "\n\n" +
              string.Format(Textos.Instancia.OrganizarPlantillaGlobo, _catalogoCargado.Serie, nombre);

        ToolTip.SetTip(txtPlantilla, Globo(globo));
        ToolTip.SetTip(lblVistaPrevia, Globo(globo));
    }

    /// <summary>
    /// Un globo con el texto ajustado. Cada llamada crea el suyo: un mismo elemento visual no
    /// puede colgar de dos sitios, así que compartirlo dejaría el segundo en blanco.
    /// </summary>
    private static TextBlock Globo(string texto) => new()
    {
        Text = texto,
        MaxWidth = 460,
        TextWrapping = TextWrapping.Wrap,
    };

    // ─────────────────────────── catálogos ───────────────────────────

    /// <summary>Abre el explorador del catálogo elegido, para verificar propuestas.</summary>
    private async Task AbrirExplorador()
    {
        if (_catalogoCargado == null)
        {
            await Aviso(Textos.Instancia.OrganizarElegirCatalogoPrimero);
            return;
        }
        // Se le pasa lo analizado para que cada episodio pueda decir si lo tienes y
        // en qué fichero. Si no hay nada analizado va vacío y el explorador calla:
        // decir «te falta» sin haber mirado ningún disco sería inventárselo.
        new Catalogo(_catalogoCargado, loQueHay: _filas.Select(f => f.Res).ToList())
        { }.Show();
    }

    private async Task ImportarCatalogo()
    {
        var elegido = await Selector.FicheroAsync(Ventana, Textos.Instancia.OrganizarImportarTitulo,
                                                  "reindex/1.0", "*.json");
        if (elegido is null) return;

        try
        {
            var guardado = ReindexStore.ImportarCatalogo(elegido);
            _catalogoElegido = guardado;
            // Importar TAMBIÉN es elegir: sin esto, quitar un catálogo y reimportarlo dejaba
            // la preferencia vacía y el siguiente arranque caía al primero por alfabeto.
            ReindexStore.GuardarUltimoCatalogo(guardado.Ruta);
            CargarCatalogos();
            Escribir(string.Format(Textos.Instancia.OrganizarLogCatalogoImportado,
                                   guardado.Serie, guardado.Episodios));
            ActualizarEstado();
        }
        catch (ReindexCatalogException ex) { Aviso(ex.Message); }
        catch (Exception ex) { Aviso(string.Format(Textos.Instancia.OrganizarNoSePudoImportar, ex.Message)); }
    }

    /// <summary>
    /// Especificación del formato. Va al repositorio y no a un texto embebido a propósito:
    /// así se corrige sin publicar una versión, y siempre se lee la vigente.
    /// </summary>
    private const string UrlEspecificacion =
        "https://github.com/luishidalgoa/ondine/blob/main/docs/catalogo-reindex.md";

    private async Task AbrirEspecificacion()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UrlEspecificacion)
            { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            await Aviso(string.Format(Textos.Instancia.OrganizarNoSeAbrioDoc, ex.Message, UrlEspecificacion));
        }
    }

    /// <summary>
    /// Abre el generador del encargo para la IA. Se le sugiere el nombre de la serie que
    /// tengas elegida, que es el caso más común: ampliar un catálogo que ya usas.
    /// </summary>
    private async Task AbrirGeneradorDePrompt()
    {
        var ventana = new Encargo(_catalogoElegido?.Serie ?? "")
        { };
        await ventana.ShowDialog(Ventana!);
    }

    /// <summary>
    /// Guarda un catálogo de ejemplo VÁLIDO para editar. Partir de algo que ya funciona
    /// evita el peor arranque posible: escribir el JSON a ciegas y que el primer intento
    /// de importar sea una lista de errores.
    /// </summary>
    private async Task GuardarEjemplo()
    {
        var destino = await Selector.GuardarComoAsync(
            Ventana, Textos.Instancia.OrganizarGuardarEjemploTitulo,
            "mi-serie.reindex.json", "reindex/1.0", "*.json");
        if (destino is null) return;

        try
        {
            File.WriteAllText(destino, ReindexCatalog.Ejemplo, new System.Text.UTF8Encoding(false));
            Escribir(string.Format(Textos.Instancia.OrganizarLogEjemploGuardado, destino));

            var r = await Dialogo.Confirmar(Ventana, Textos.Instancia.OrganizarTitulo,
                Textos.Instancia.OrganizarEjemploGuardado);
            if (r) AbrirEspecificacion();
        }
        catch (Exception ex) { Aviso(string.Format(Textos.Instancia.OrganizarNoSeGuardoEjemplo, ex.Message)); }
    }

    // ─────────────────────────── simulación ───────────────────────────

    private async void Simular()
    {
        // Lo que se analiza es lo que hay en disco AHORA, no lo que había al elegir el catálogo.
        RelerCatalogoSiHaCambiado();

        // Se RE-ESCANEA siempre: tras aplicar, la lista vieja apunta a nombres que ya no
        // existen, y simular sobre ella re-resolvía el pasado — la tabla enseñaba los
        // mismos «Corregido» de antes como si aplicar no hubiera hecho nada.
        var carpetaActual = txtCarpeta.Text?.Trim() ?? "";
        // En un hilo aparte: enumerar cientos de ficheros sobre OneDrive es un viaje de red
        // por carpeta, y hecho en el hilo de interfaz congelaba el clic de «Analizar».
        _raices = RaicesActuales();
        var raicesDeAhora = _raices;
        try
        {
            _ficherosTodos = await Task.Run(() => LibraryScan.Escanear(raicesDeAhora, Engine.VideoExtensions));
            // Solo las temporadas que están marcadas: el resto ni se abre, que es donde se gana el tiempo.
            _ficheros = LibraryScan.SinTemporadas(raicesDeAhora, _ficherosTodos, _temporadasApartadas);
        }
        catch { /* la carpeta puede haber desaparecido; el guard de abajo lo dice */ }

        // Una carpeta de películas no se identifica con la cascada de episodios:
        // no hay número, ni temporada, ni catálogo de hermanas con las que
        // compararse. Se dice y se para, en vez de no hacer nada en silencio —que
        // es lo que pasaba antes, porque abajo hay un guard que pedía catálogo y
        // una carpeta de películas nunca lo tiene.
        if (_catalogoCargado == null || _ficheros.Length == 0) return;

        // Los que el catálogo marca como «déjalo como está» NO se filtran: siguen en la tabla,
        // pero el motor los saca en verde y sin propuesta. Quitarlos de la lista daría a entender
        // que el fichero ya no está en la carpeta, y sí está.
        int dejadosComoEstan = _catalogoCargado.DejarComoEsta.Count == 0
            ? 0
            : _ficheros.Count(_catalogoCargado.SeDejaComoEsta);
        if (dejadosComoEstan > 0)
            Escribir(string.Format(Textos.Instancia.OrganizarLogDejadosComoEstan, dejadosComoEstan));

        // Se recuerda esta carpeta para este catálogo: la próxima vez que lo elijas se pre-rellena
        // sola y no tienes que volver a emparejar carpeta y catálogo.
        if (_catalogoElegido != null)
        {
            ReindexStore.GuardarCarpetaDeCatalogo(_catalogoElegido.Ruta, carpetaActual);
            ActualizarVinculo();   // que se vea al momento que ha quedado vinculada
        }

        // Las etapas viven en la pantalla de inicio: al re-simular desde la revisión (botón
        // de abajo) no hay dónde pintarlas y se va directo al resultado.
        bool animar = vistaInicio.IsVisible;

        btnSimular.IsEnabled = btnSimularGrande.IsEnabled = btnCarpeta.IsEnabled = false;
        lblEstadoOrg.Text = Textos.Instancia.OrganizarIdentificando;

        if (animar)
        {
            panelReposo.IsVisible = false;
            panelEtapas.IsVisible = true;
            _pasos.Reiniciar();
            EncenderHaz();
        }

        var catalogo = _catalogoCargado;
        var ficheros = _ficheros;
        var decisiones = _decisiones;
        var modo = ModoActual();   // se lee AQUÍ: dentro del Task.Run no se puede tocar el ComboBox
        var numeracion = NumeracionActual();

        try
        {
            // ── Etapa 1: leer las señales de los nombres ──
            if (animar) _pasos.EnCurso(0);
            var señales = await ConTiempoDeVerse(Task.Run(() =>
                // El título del CONTENEDOR sigue sin leerse aquí: exigiría un ffprobe por
                // fichero y «Simular» dejaría de ser inmediato en bibliotecas de cientos.
                // Eso se hace luego, y solo con lo que quede en duda.
                //
                // El del .nfo SÍ, y de todos. Leerlo solo de los dudosos dejaba fuera el
                // caso que costó caro: un fichero identificado por su número puede quedar
                // seguro Y equivocado, y entonces nadie llega a mirar el .nfo que lo
                // habría desmentido. Medido, el motivo para no hacerlo no existe: 91 ms
                // los 59 ficheros de una carpeta real, 12 KB en total.
                ficheros
                    .AsParallel()
                    .AsOrdered()
                    // La duración NO sale de abrir el fichero: se lee de la ficha que
                    // Windows guarda aparte del contenido, así que los que están en la
                    // nube siguen sin descargarse. Medido: ~60 ms cada uno, y por eso va
                    // en paralelo -en una carpeta de 300 serían veinte segundos seguidos-.
                    // Si no se sabe, se queda en null y el motor se calla; nunca se cae
                    // en abrirlo como respaldo.
                    .Select(f => SignalExtractor.Extract(
                        f,
                        new DirectoryInfo(Path.GetDirectoryName(f)!).Name,
                        TituloCompanero.Leer(f),
                        duracion: FichaDeWindows.Duracion(f)))
                    .ToList()), animar);
            if (animar)
                _pasos.Hecha(0, señales.Count == 1
                    ? Textos.Instancia.OrganizarPasoUnNombre
                    : string.Format(Textos.Instancia.OrganizarPasoNombres, señales.Count));

            // ── Etapa 2: el motor, fuera del hilo de interfaz ──
            if (animar)
            {
                _pasos.EnCurso(1);
                _pasos.Detalle(1, string.Format(Textos.Instancia.OrganizarPasoCotejando,
                    señales.Count, catalogo.Serie));
            }
            // Lo que ya se calculó en otros análisis de este catálogo. Comparar cada fichero
            // con cada episodio es lo único caro de «Analizar»; si el nombre y el catálogo
            // son los mismos, el parecido también, así que no se rehace. Un catálogo editado o
            // un fichero renombrado cambian la clave y se calculan de nuevo: no hay forma de
            // quedarse con un dato viejo (ver MemoriaDeParecidos).
            var memoria = await Task.Run(() => ReindexStore.CargarParecidos(catalogo));
            var resoluciones = await ConTiempoDeVerse(
                Task.Run(() => ReindexEngine.Resolve(señales, catalogo, decisiones, modo, memoria, numeracion)), animar);

            // ── Etapa 2b: metadatos SOLO de los dudosos ──
            // El contenedor suele llevar el título grabado («title» del MKV) aunque el
            // nombre no lo traiga — el caso de los S2018E01 pelados. Se lee únicamente de
            // los que quedaron en duda, y de esos solo los que están en el disco: abrir un
            // fichero sincronizado «bajo demanda» lo descarga entero. Tope de 80.
            _dudososEnNube = 0;   // cada simulación parte de cero
            var dudosos = resoluciones
                .Where(x => x.EsDuda && string.IsNullOrEmpty(x.Archivo.TituloMeta) &&
                            string.IsNullOrEmpty(x.Archivo.Error))
                .Select(x => x.Archivo.Path)
                .Take(80)
                .ToList();
            if (dudosos.Count > 0)
            {
                // Esta es la parte LENTA de verdad -abre ficheros, uno a uno- y la que
                // mas se parecia a un cuelgue: el rotulo seguia diciendo «identificando»
                // mientras por debajo se sondeaban ochenta videos.
                if (animar)
                    _pasos.Detalle(1, string.Format(
                        Textos.Instancia.OrganizarPasoTitulosGrabados, dudosos.Count));
                Escribir(string.Format(Textos.Instancia.OrganizarLogBuscandoTitulos, dudosos.Count));
                var metadatos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int enNube = 0;
                await Task.Run(async () =>
                {
                    // De ocho en ocho: cada sondeo levanta un proceso de ffprobe, y ochenta
                    // a la vez castigan el disco sin acabar antes.
                    using var turno = new SemaphoreSlim(8);
                    var tareas = dudosos.Select(async ruta =>
                    {
                        await turno.WaitAsync();
                        try
                        {
                            // El .nfo compañero primero: es un XML minúsculo y trae el título
                            // en limpio.
                            var nfo = Path.ChangeExtension(ruta, ".nfo");
                            string? t = null;
                            if (File.Exists(nfo))
                                try { t = NfoTitulo.Extraer(File.ReadAllText(nfo)); } catch { }

                            // Y si no lo hay, el contenedor... salvo que el vídeo sea un
                            // marcador de «Archivos a petición»: abrirlo para mirar una
                            // etiqueta se lo descargaría ENTERO (medido: 277 MB en 18 s).
                            // Identificar una carpeta no puede gastarle a nadie gigabytes
                            // sin avisar, así que ahí se para.
                            if (t == null)
                            {
                                if (Nube.EsMarcador(ruta)) Interlocked.Increment(ref enNube);
                                else t = await Engine.LeerTituloAsync(ruta);
                            }
                            if (t != null) lock (metadatos) metadatos[ruta] = t;
                        }
                        finally { turno.Release(); }
                    });
                    await Task.WhenAll(tareas);
                });

                _dudososEnNube = enNube;
                if (enNube > 0)
                    Escribir(string.Format(Textos.Instancia.OrganizarLogSoloEnLaNube, enNube));

                if (metadatos.Count > 0)
                {
                    // Con los títulos en la mano, se re-resuelve TODO el lote: las reglas de
                    // deduplicación miran al conjunto y parchear filas sueltas las esquivaría.
                    for (int i = 0; i < señales.Count; i++)
                        if (metadatos.TryGetValue(señales[i].Path, out var titulo))
                            // La duración se ARRASTRA. Este segundo pase existe para reidentificar con el
                            // título que trajo el .nfo o el contenedor, y volver a extraer desde cero
                            // se la llevaba por delante: los ficheros que TENÍAN .nfo -justo los mejor
                            // documentados- salían sin duración y el reloj se quedaba sin datos con
                            // los que aprender. Volver a leerla aquí costaría otros 60 ms por fichero
                            // para obtener exactamente lo mismo.
                            señales[i] = SignalExtractor.Extract(
                                señales[i].Path, señales[i].Carpeta, titulo,
                                duracion: señales[i].Duracion);
                    resoluciones = await Task.Run(() => ReindexEngine.Resolve(señales, catalogo, decisiones, modo, memoria, numeracion));
                    Escribir(string.Format(Textos.Instancia.OrganizarLogTitulosMetadatos, metadatos.Count));
                }
            }

            // Guardar lo aprendido no hace esperar a nadie: va en segundo plano y, si falla,
            // el único efecto es que la próxima vez se calcula otra vez.
            _ = Task.Run(() => ReindexStore.GuardarParecidos(memoria));

            if (animar) _pasos.Hecha(1, string.Format(Textos.Instancia.OrganizarPasoContra, catalogo.Serie));

            // ── Etapa 3: montar la tabla ──
            // El respiro de antes deja al arco pintarse: montar filas bloquea el hilo de
            // interfaz y sin él esta etapa pasaría de pendiente a hecha sin verse en curso.
            if (animar)
            {
                _pasos.EnCurso(2);
                _pasos.Detalle(2, Textos.Instancia.OrganizarPasoOrdenando);
                await Task.Delay(220);
            }

            _filas.Clear();
            // Un análisis nuevo empieza en el orden natural por temporada: se retira cualquier
            // orden por cabecera que hubiera quedado de antes.
            QuitarOrdenManual();
            foreach (var r in resoluciones)
            {
                var fila = new OrganizarRow(r, catalogo, _plantilla,
                    LibraryScan.Etiqueta(LibraryScan.Grupo(LibraryScan.RaizDe(raicesDeAhora, r.Archivo.Path), r.Archivo.Path)));
                // Lo que apartaste la última vez sigue apartado: es toda la razón de ser de
                // la cola — no volver a buscarlo entre cientos al reabrir la app.
                if (_revision.Tiene(fila.RutaActual)) fila.Apartada = true;
                _filas.Add(fila);
            }

            int temporadas = RecalcularSeparadores();
            int listos = _filas.Count(f => f.ListoParaAplicar);
            if (animar)
            {
                _pasos.Hecha(2);
                // La fusión final: los tres pasos se funden en un solo check con destello.
                // Merece verse entera antes de saltar a la tabla — es la recompensa.
                _pasos.Terminado(Textos.Instancia.OrganizarPasoListo,
                    listos == 1
                        ? Textos.Instancia.OrganizarPasoUnListo
                        : string.Format(Textos.Instancia.OrganizarPasoListos, listos));
                await Task.Delay(1100);
            }

            MostrarRevision();
            ActualizarContadores();
            Escribir(string.Format(Textos.Instancia.OrganizarLogAnalisis, _filas.Count, catalogo.Serie) +
                     (temporadas > 0
                         ? string.Format(Textos.Instancia.OrganizarLogAnalisisTemporadas, temporadas)
                         : "."));
        }
        catch (Exception ex) { Aviso(string.Format(Textos.Instancia.OrganizarAnalisisFallo, ex.Message)); }
        finally
        {
            if (animar)
            {
                ApagarHaz();
                panelEtapas.IsVisible = false;
                panelReposo.IsVisible = true;
            }
            btnCarpeta.IsEnabled = true;
            ActualizarEstado();
        }
    }

    /// <summary>
    /// Espera la tarea, y con animación le garantiza un mínimo en pantalla: una etapa que
    /// entra y sale en 40 ms no informa, parpadea.
    /// </summary>
    private static async Task<T> ConTiempoDeVerse<T>(Task<T> tarea, bool animar)
    {
        if (animar) await Task.WhenAll(tarea, Task.Delay(300));
        return await tarea;
    }

    // ── el haz que rodea el panel mientras se identifica ──

    /// <summary>
    /// La espera mientras identifica.
    ///
    /// <para>
    /// En WPF esto encendía además un «haz» giratorio por el borde del panel: un degradado
    /// animado con <c>BeginAnimation</c> sobre el ángulo de una transformación. Eso no se
    /// porta —es un adorno que aquí costaría una animación escrita a mano— y de paso se va
    /// con él la trampa que traía: la animación era <c>RepeatBehavior.Forever</c>, y una que
    /// se quedara viva mantiene su objeto en pie y obliga a pintar en cada fotograma. Es
    /// exactamente el fallo que costó un 11 % de núcleo en el reproductor.
    /// </para>
    /// <para>
    /// Lo que hacía falta —decir que está trabajando— lo dicen los círculos de espera y el
    /// rótulo, que sí están.
    /// </para>
    /// </summary>
    private readonly CirculosCargando _espera = new() { IsVisible = false };

    private void EncenderHaz() => _espera.IsVisible = true;

    private void ApagarHaz() => _espera.IsVisible = false;

    private void VolverAlInicio()
    {
        MostrarInicio();
        ActualizarContadores();
        ActualizarEstado();
    }

    /// <summary>
    /// Vuelve al estado de partida: la tabla se tira y se enseña la pantalla de
    /// entrada.
    ///
    /// <para>
    /// Aquí se decide cuál de las dos vistas de SERIE toca —entrada o revisión—,
    /// pero no si se ve una vista de serie: eso lo decide el tipo de biblioteca,
    /// y lo decide <see cref="AplicarTipo"/>, en un solo sitio. Sin esa llamada
    /// del final, elegir carpeta en modo Películas volvía a pintar la pantalla de
    /// series ENCIMA de la de películas, las dos a la vez: esto la mostraba a
    /// ciegas y nadie volvía a mirar el tipo después.
    /// </para>
    /// </summary>
    private void MostrarInicio()
    {
        _filas.Clear();
        _fase = Fase.Inicio;
        bannerAplicado.IsVisible = false;
        AplicarTipo();
    }

    private void MostrarRevision()
    {
        _fase = Fase.Revision;
        bannerAplicado.IsVisible = false;
        AplicarTipo();
    }

    // ─────────────────────────── contadores y filtro ───────────────────────────

    /// <summary>
    /// Pinta el resumen del lote. Lo que se DECIDE -cuantos hay de cada cosa, que se puede
    /// pulsar, que promete el boton de aplicar- lo calcula <see cref="ResumenDelLote"/>, que
    /// vive en el motor y tiene pruebas. Aqui solo se reparte por la pantalla.
    /// </summary>
    private void ActualizarContadores()
    {
        var r = ResumenDelLote.De(_filas.Select(ComoFilaDelLote), _catalogoCargado != null);

        runLimpios.Text = string.Format(Textos.Instancia.OrganizarChipCorrectos, r.Limpios);
        runCorregidos.Text = string.Format(Textos.Instancia.OrganizarChipConCambios, r.Corregidos);
        runEspeciales.Text = string.Format(Textos.Instancia.OrganizarChipEspeciales, r.Especiales);
        runConflictos.Text = string.Format(Textos.Instancia.OrganizarChipConflictos, r.Conflictos);
        runErrores.Text = string.Format(Textos.Instancia.OrganizarChipErrores, r.Errores);

        ActualizarBotonCola();

        chipEspeciales.IsEnabled = r.Especiales > 0;
        chipConflictos.IsEnabled = r.Conflictos > 0;
        chipErrores.IsEnabled = r.Errores > 0;
        btnConfirmarEspeciales.IsEnabled = r.PuedeConfirmarEspeciales;

        lblAplicar.Text = r.ModoAplicar switch
        {
            ModoDeAplicar.Nada => Textos.Instancia.Aplicar,
            ModoDeAplicar.Todos => string.Format(Textos.Instancia.OrganizarAplicarMarcados, r.Marcados),
            _ => string.Format(Textos.Instancia.OrganizarAplicarDe, r.Marcados, r.Listos),
        };
        btnAplicar.IsEnabled = r.PuedeAplicar;
        ToolTip.SetTip(btnAplicar, Textos.Instancia.OrganizarAplicarAyudaDetalle);
        btnAceptarVerdes.IsEnabled = r.PuedeAceptarVerdes;

        btnQueFalta.IsEnabled = r.PuedeCompararCatalogo;
        btnReordenar.IsEnabled = r.PuedeReordenar;

        ContarLasIguales();

        btnPartirSegmentos.IsEnabled = r.PuedePartir;
        btnPartirSegmentos.Content = r.PuedePartir
            ? string.Format(Textos.Instancia.OrganizarPartirSegmentosN, r.Partibles)
            : Textos.Instancia.OrganizarPartirSegmentos;

        lblEstadoOrg.Text = string.Format(Textos.Instancia.OrganizarResumen, r.Total, r.Listos, r.Dudas)
                            + (r.YaBien > 0
                                ? string.Format(Textos.Instancia.OrganizarResumenYaBien, r.YaBien) : "")
                            + (_dudososEnNube > 0
                                ? string.Format(Textos.Instancia.OrganizarResumenNube, _dudososEnNube) : "");

        if (r.AvisarDeDudas)
        {
            lblBannerAviso.Text = string.Format(Textos.Instancia.OrganizarBannerDudas, r.Dudas, r.Total)
                                  + ExplicarPorQueTantasDudas();
            bannerAviso.IsVisible = true;
        }
        else bannerAviso.IsVisible = false;
    }

    /// <summary>
    /// La fila, reducida a lo que el resumen cuenta.
    ///
    /// <para>
    /// <c>EstadoVisible</c> y no <c>Res.Estado</c>: lo ya aplicado cuenta como limpio, porque
    /// esta bien en el disco y no queda nada que hacerle.
    /// </para>
    /// </summary>
    private static FilaDelLote ComoFilaDelLote(OrganizarRow f) => new(
        f.EstadoVisible,
        f.ListoParaAplicar,
        f.Marcado,
        f.EsDuda,
        f.SinCambios,
        EsPartible(f));

    private string ExplicarPorQueTantasDudas()
    {
        var avisos = _catalogoCargado?.Advertencias ?? Array.Empty<string>();
        // Se compara con el aviso ENTERO, no con un trozo suelto de su texto: los avisos
        // del catálogo ya vienen traducidos, y un «Contains("Sin fechas")» solo acertaba
        // con la app en castellano — en inglés esta explicación no salía nunca.
        if (avisos.Contains(Textos.Instancia.ReindexAvisoSinNingunaFecha))
            return Textos.Instancia.OrganizarDudasSinFechas;
        return Textos.Instancia.OrganizarDudasRevisa;
    }

    /// <summary>
    /// Volver a pinchar una fila ya abierta la cierra. Sin esto, el resolutor se queda
    /// desplegado y la única forma de recogerlo es abrir otra fila.
    ///
    /// Solo cuenta el clic sobre una CELDA: dentro del desplegable hay botones («Cambiar a
    /// E318»), y si el clic ahí también cerrara la fila, elegir un candidato sería imposible.
    /// </summary>
    private async void OnTablaClic(object sender, PointerPressedEventArgs e)
    {
        // Solo el botón izquierdo. El derecho abre el menú contextual, y aquí lo trataba como
        // un clic cualquiera: sobre una fila ya seleccionada la DESMARCABA (más abajo) y se
        // comía la pulsación, así que el menú se abría sobre una tabla sin selección.
        if (!e.GetCurrentPoint(tabla).Properties.IsLeftButtonPressed) return;

        // Doble clic = ver el video en el reproductor del sistema: ante la duda de que
        // capitulo es, mirarlo gana a cualquier metadato. Va antes que el cierre de fila
        // para que el segundo clic no la recoja.
        if (e.ClickCount == 2 &&
            Ascender<CheckBox>(e.Source as Visual) == null &&
            Ascender<DataGridRow>(e.Source as Visual)?.DataContext is OrganizarRow filaVideo)
        {
            // Reproductor INTEGRADO en modo focus, no una ventana del sistema: la pregunta
            // es «¿qué capítulo es?» y la respuesta debe estar a un Esc de distancia. Si el
            // códec no está soportado, la propia ventana ofrece el reproductor del sistema.
            await ReproducirFila(filaVideo);
            e.Handled = true;
            return;
        }

        // Un clic que nace en una casilla es PARA la casilla. Este manejador oye el clic
        // antes que ella (los Preview van de fuera adentro), y sin esta salida se lo comía
        // cuando la fila estaba seleccionada: la casilla parecía muerta con el ratón — y la
        // verificación por accesibilidad no lo cazó porque conmuta sin pasar por el ratón.
        // De paso, aquí arranca el marcado por arrastre: se anota el valor del primer
        // toque y el movimiento lo va contagiando a las filas que cruces.
        if (Ascender<CheckBox>(e.Source as Visual) is
            { DataContext: OrganizarRow filaMarca } && filaMarca.ListoParaAplicar)
        {
            _pintando = !filaMarca.Marcado;
            filaMarca.Marcado = _pintando.Value;
            ActualizarContadores();
            e.Handled = true;   // que el CheckBox no vuelva a conmutar lo ya conmutado
            return;
        }

        var celda = Ascender<DataGridCell>(e.Source as Visual);
        if (celda == null) return;

        var fila = Ascender<DataGridRow>(celda);
        if (fila is not { IsSelected: true }) return;

        tabla.SelectedItem = null;
        e.Handled = true;
    }

    /// <summary>La fila sobre la que se abrió el menú contextual: la que sus órdenes usan.</summary>
    private OrganizarRow? _filaDelMenu;

    /// <summary>Valor que se está «pintando» al arrastrar sobre las casillas. Null = no hay arrastre.</summary>
    private bool? _pintando;

    /// <summary>
    /// Marca en tanda: con el botón pulsado, cada fila que cruces recibe el valor del primer
    /// toque (no se alterna fila a fila, que dejaría un patrón de ajedrez si pasas dos veces).
    /// </summary>
    private void OnTablaArrastre(object sender, PointerEventArgs e)
    {
        if (_pintando is not bool valor) return;
        if (!e.GetCurrentPoint(tabla).Properties.IsLeftButtonPressed) { _pintando = null; return; }

        var fila = Ascender<DataGridRow>(e.Source as Visual);
        if (fila?.DataContext is OrganizarRow f && f.ListoParaAplicar && f.Marcado != valor)
        {
            f.Marcado = valor;
            ActualizarContadores();
        }
    }

    /// <summary>
    /// Sube por el árbol visual hasta encontrar un ancestro de ese tipo.
    ///
    /// <para>
    /// En WPF esto recorría <c>DependencyObject</c> con <c>VisualTreeHelper.GetParent</c>;
    /// aquí es <c>Visual</c> y <c>GetVisualParent()</c>. Es la misma idea con otros nombres.
    /// </para>
    /// </summary>
    private static T? Ascender<T>(Visual? d) where T : Visual
    {
        while (d != null && d is not T) d = d.GetVisualParent();
        return d as T;
    }

    /// <summary>
    /// Orden por cabecera con tri-estado: 1.º clic ascendente, 2.º descendente, 3.º sin orden.
    /// «Sin orden» devuelve el orden natural por temporada —el único en que las bandas de
    /// separación tienen sentido—, de modo que mientras hay orden manual esas bandas se ocultan.
    /// </summary>
    private void OnTablaSorting(object sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;   // gestionamos el ciclo a mano para poder «quitar el orden»
        var col = e.Column;
        if (string.IsNullOrEmpty(col.SortMemberPath)) return;

        var vista = _vista;
        if (vista == null) return;

        // El estado actual sale de LA VISTA y no de la columna: en WPF cada columna llevaba
        // su SortDirection y se apagaban a mano las demas; aqui esa propiedad es de solo
        // lectura y quien sabe como esta ordenado es la vista. Sale mejor: no hay forma de
        // dejar dos columnas diciendo que ordenan a la vez.
        var actual = vista.SortDescriptions
            .FirstOrDefault(d => d.PropertyPath == col.SortMemberPath);

        ListSortDirection? siguiente =
            actual is null ? ListSortDirection.Ascending
            : actual.Direction == ListSortDirection.Ascending ? ListSortDirection.Descending
            : null;   // descendente → se quita el orden

        vista.SortDescriptions.Clear();

        if (siguiente is { } dir)
            vista.SortDescriptions.Add(DataGridSortDescription.FromPath(col.SortMemberPath, dir));

        _ordenManual = siguiente != null;
        RecalcularSeparadores();   // reordena las bandas (o las oculta si hay orden manual)
    }

    /// <summary>Retira el orden por cabecera y vuelve al orden natural por temporada.</summary>
    private void QuitarOrdenManual()
    {
        _ordenManual = false;
        // En WPF se apagaba la flecha columna a columna; aquí SortDirection es de
        // solo lectura y el orden vive en la vista, así que se quita de ahí y las
        // cabeceras se enteran solas.
        var vista = _vista;
        vista?.SortDescriptions.Clear();
    }

    /// <summary>
    /// Marca qué fila abre cada temporada, que es la que lleva encima la banda separadora.
    ///
    /// <para>
    /// Se calcula sobre la vista YA FILTRADA, no sobre <c>_filas</c>: si escondes las limpias,
    /// la banda tiene que salir sobre la primera que quede —no sobre una que no se ve— y el
    /// recuento tiene que ser el de las visibles. Por eso lo que se le pasa al motor son los
    /// grupos de <c>visibles</c> y no los de la colección entera.
    /// </para>
    /// <para>
    /// Dónde va cada banda y cuántas filas cubre lo dice <see cref="BandasDeGrupo"/>, que vive
    /// en el motor y tiene sus pruebas —incluida la de que con una sola temporada no se pone
    /// ninguna, porque repetiría lo que ya dice el cuadro de la carpeta y se comería una fila
    /// por nada—. Aquí queda lo de la pantalla: apagar las de antes y escribir el rótulo, que
    /// es el único trozo que necesita el catálogo de textos.
    /// </para>
    /// </summary>
    /// <returns>Cuántas temporadas han quedado separadas. 0 = no hay nada que separar.</returns>
    private int RecalcularSeparadores()
    {
        var vista = _vista;
        if (vista == null) return 0;

        var visibles = vista.Cast<OrganizarRow>().ToList();
        foreach (var f in visibles) { f.PrimeraDeGrupo = false; f.GrupoConteo = ""; }

        var bandas = BandasDeGrupo.Calcular(visibles.Select(f => f.Grupo).ToList(), _ordenManual);
        foreach (var b in bandas)
        {
            visibles[b.Indice].PrimeraDeGrupo = true;
            visibles[b.Indice].GrupoConteo = b.Cuantos == 1
                ? Textos.Instancia.OrganizarGrupoUnFichero
                : string.Format(Textos.Instancia.OrganizarGrupoFicheros, b.Cuantos);
        }
        return bandas.Count;
    }

    private void AplicarFiltro()
    {
        var vista = _vista;
        if (vista == null) return;

        var estados = new List<ReindexEstado>();
        if (chipLimpios.IsChecked == true) estados.Add(ReindexEstado.Limpio);
        if (chipCorregidos.IsChecked == true) estados.Add(ReindexEstado.Corregido);
        if (chipEspeciales.IsChecked == true) estados.Add(ReindexEstado.Especial);
        if (chipConflictos.IsChecked == true) estados.Add(ReindexEstado.Conflicto);
        if (chipErrores.IsChecked == true) estados.Add(ReindexEstado.Error);

        // La regla entera —los distintivos que se suman, «solo dudas», y la búsqueda con lo
        // de que una fila ya aplicada solo se encuentra por su nombre nuevo— vive en el
        // motor y tiene pruebas. Aquí solo se recogen los interruptores.
        var filtro = FiltroDeFilas.De(estados, chipDudas.IsChecked == true, txtBuscarTabla.Text);

        if (filtro.NoFiltraNada)
        { vista.Filter = null; RecalcularSeparadores(); return; }

        vista.Filter = o => o is OrganizarRow f && filtro.Pasa(
            new FiltroDeFilas.Fila(f.EstadoVisible, f.EsDuda,
                new FilaBuscable(f.Aplicado, f.Original, f.Propuesta, f.NombreNuevo)));

        // Las bandas dependen de lo que quede visible, así que se rehacen tras cada filtro
        RecalcularSeparadores();
    }

    /// <summary>Una entrada de la cola, tal como se ve en el desplegable.</summary>
    private sealed class EnLaCola
    {
        public required string Ruta { get; init; }
        public required string Nombre { get; init; }
        /// <summary>Dónde está o en qué estado: para reconocerlo sin abrir nada.</summary>
        public required string Detalle { get; init; }
    }

    /// <summary>
    /// Mete la fila en la cola, o la saca si ya estaba. UN CLIC: no pregunta nada.
    ///
    /// Es una cola de las de «esto lo miro luego», no un formulario. Cada pregunta de más
    /// entre el impulso y el resultado es una razón para no usarla.
    /// </summary>
    private void AlternarApartada(OrganizarRow? f)
    {
        if (f == null) return;

        if (f.Apartada)
        {
            _revision.Sacar(f.RutaActual);
            f.Apartada = false;
            Escribir(string.Format(Textos.Instancia.OrganizarLogSaleDeLaCola, f.Original));
        }
        else
        {
            _revision.Meter(f.RutaActual);
            f.Apartada = true;
            Escribir(string.Format(Textos.Instancia.OrganizarLogALaCola, f.Original));
        }

        GuardarRevision();
        ActualizarBotonCola();
        if (btnCola.IsChecked == true) PintarCola();
    }

    private void GuardarRevision()
    {
        try { ReindexStore.GuardarRevision(_revision); }
        catch (Exception ex)
        { Escribir(string.Format(Textos.Instancia.OrganizarLogNoSeGuardoCola, ex.Message)); }
    }

    /// <summary>El botón lleva el número puesto: sin abrirlo ya sabes si hay algo dentro.</summary>
    private void ActualizarBotonCola()
    {
        int n = _revision.Cuantos;
        runCola.Text = n == 0
            ? Textos.Instancia.OrganizarCola
            : string.Format(Textos.Instancia.OrganizarColaN, n);
        btnCola.IsEnabled = true;   // se puede abrir vacía: dice cómo se llena
    }

    /// <summary>
    /// Rehace la lista del desplegable. Se hace al ABRIRLO y no en cada cambio: es el único
    /// momento en que se mira, y así una cola larga no cuesta nada mientras trabajas.
    /// </summary>
    private void PintarCola()
    {
        var enTabla = _filas.ToDictionary(f => f.RutaActual, f => f, StringComparer.OrdinalIgnoreCase);

        var items = _revision.Todos.Select(a =>
        {
            enTabla.TryGetValue(a.Ruta, out var fila);
            return new EnLaCola
            {
                Ruta = a.Ruta,
                Nombre = Path.GetFileName(a.Ruta),
                // Si el fichero no está en esta simulación se dice, en vez de dejar que
                // pulses y no pase nada: casi siempre es que estás en otra carpeta.
                Detalle = fila != null
                    ? $"{fila.EstadoTexto} · {Path.GetFileName(Path.GetDirectoryName(a.Ruta)) ?? ""}"
                    : (File.Exists(a.Ruta)
                        ? Textos.Instancia.OrganizarColaNoEnAnalisis
                        : Textos.Instancia.OrganizarColaNoEstaEnDisco),
            };
        }).ToList();

        listaCola.ItemsSource = items;
        bool hay = items.Count > 0;
        visorCola.IsVisible = hay;
        lblColaVacia.IsVisible = !hay;
        btnVaciarCola.IsEnabled = hay;
    }

    /// <summary>
    /// Saltar al fichero: se selecciona y se trae a la vista. Si no está en esta simulación
    /// —otra carpeta, otra serie— se abre su carpeta, que es lo único útil que queda.
    /// </summary>
    private async void OnIrAFicheroDeLaCola(object sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not string ruta) return;

        var fila = _filas.FirstOrDefault(f =>
            string.Equals(f.RutaActual, ruta, StringComparison.OrdinalIgnoreCase));

        if (fila == null)
        {
            btnCola.IsChecked = false;
            if (File.Exists(ruta)) AbrirCarpetaDe(ruta);
            else await Aviso(string.Format(Textos.Instancia.OrganizarColaYaNoEsta, Path.GetFileName(ruta)));
            return;
        }

        btnCola.IsChecked = false;
        // Un filtro puesto puede estar escondiendo justo esta fila, y entonces «ir» no
        // llevaría a ninguna parte. Se quita: has pedido ver ESTE fichero.
        if (_vista?.Filter != null &&
            !_vista!.Filter(fila))
            LimpiarFiltros();

        tabla.SelectedItem = fila;
        tabla.ScrollIntoView(fila, null);
        tabla.Focus();
    }

    private void OnQuitarDeLaCola(object sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not string ruta) return;
        _revision.Sacar(ruta);
        foreach (var f in _filas)
            if (string.Equals(f.RutaActual, ruta, StringComparison.OrdinalIgnoreCase))
                f.Apartada = false;
        GuardarRevision();
        ActualizarBotonCola();
        PintarCola();
    }

    private async Task VaciarCola()
    {
        if (_revision.Cuantos == 0) return;
        if (!await Dialogo.Confirmar(Ventana, Textos.Instancia.OrganizarVaciarCola,
                string.Format(Textos.Instancia.OrganizarVaciarColaMensaje, _revision.Cuantos)))
            return;

        foreach (var a in _revision.Todos.ToList()) _revision.Sacar(a.Ruta);
        foreach (var f in _filas) f.Apartada = false;
        GuardarRevision();
        ActualizarBotonCola();
        PintarCola();
        Escribir(Textos.Instancia.OrganizarLogColaVaciada);
    }

    /// <summary>Mete rutas en la cola y abre el desplegable. Solo para las pruebas.</summary>
    internal void ColaDePrueba(params string[] rutas)
    {
        foreach (var r in rutas) _revision.Meter(r);
        ActualizarBotonCola();
        btnCola.IsChecked = true;
        PintarCola();
    }

    private void LimpiarFiltros()
    {
        chipLimpios.IsChecked = chipCorregidos.IsChecked = chipEspeciales.IsChecked =
            chipConflictos.IsChecked = chipErrores.IsChecked = chipDudas.IsChecked = false;
        txtBuscarTabla.Text = "";
        AplicarFiltro();
    }

    private void FiltrarSolo(ReindexEstado estado)
    {
        chipLimpios.IsChecked = chipCorregidos.IsChecked = chipConflictos.IsChecked = chipErrores.IsChecked = false;
        chipDudas.IsChecked = false;
        chipEspeciales.IsChecked = estado == ReindexEstado.Especial;
        AplicarFiltro();
    }

    /// <summary>Da por buenas las filas verdes: no cambia nada, solo confirma lo evidente.</summary>
    private void AceptarVerdes()
    {
        int n = _filas.Count(f => f.ListoParaAplicar);
        Escribir(string.Format(Textos.Instancia.OrganizarLogVerdesAceptadas, n));
        chipDudas.IsChecked = true;   // lo interesante ya es solo lo que falta por decidir
    }

    // ─────────────────────────── resolutor ───────────────────────────

    private void OnElegirCandidato(object sender, RoutedEventArgs e)
    {
        if (sender is not Control fe || fe.Tag is not CatalogEpisode ep) return;
        if (tabla.SelectedItem is not OrganizarRow fila) return;

        fila.ElegirEpisodio(ep);
        RecordarDecision(fila, ep);
        ActualizarContadores();
        Escribir(string.Format(Textos.Instancia.OrganizarLogElegidoAMano, fila.Original, ep.Num));
    }

    /// <summary>
    /// Abre el explorador en modo elegir, arrancando con el título del fichero ya buscado:
    /// lo normal es que el episodio correcto esté a un golpe de vista.
    /// </summary>
    private async void OnElegirAMano(object sender, RoutedEventArgs e)
    {
        if (tabla.SelectedItem is not OrganizarRow fila || _catalogoCargado == null) return;

        var win = new Catalogo(_catalogoCargado, fila.Res.Archivo.TituloNombre, modoElegir: true)
        { };

        if (!await win.ShowDialog<bool>(Ventana!) || win.Elegido is not { } ep) return;

        fila.ElegirEpisodio(ep, win.SegElegido);
        RecordarDecision(fila, ep, win.SegElegido);
        ActualizarContadores();
        Escribir(win.SegElegido == null
            ? string.Format(Textos.Instancia.OrganizarLogElegidoExplorador, fila.Original, ep.Num)
            : string.Format(Textos.Instancia.OrganizarLogElegidaHistoria,
                            fila.Original, win.SegElegido, ep.Num));
    }

    // ───────────────── Partir un episodio en sus mini-historias ─────────────────

    /// <summary>
    /// Las filas que se pueden partir: identificadas, sin tocar todavía y cuyo episodio trae más
    /// de una historia. Un fichero que ya es una sola historia no se parte.
    /// </summary>
    private static bool EsPartible(OrganizarRow f) =>
        !f.Aplicado
        && f.Res.Episodio is { } ep && ep.TitulosSalida.Count > 1
        && f.Res.Archivo.SubSegmento == null
        && f.Res.Confianza == ReindexConfianza.Alta;

    private List<OrganizarRow> FilasPartibles() => _filas.Where(EsPartible).ToList();

    /// <summary>
    /// Deja un fichero por mini-historia, numeradas «1a», «1b», «1c». El reparto lo decide
    /// <see cref="SegmentSplitter"/> con los fundidos a negro y el número de historias que dice
    /// el catálogo; el corte va sin recodificar, así que no pierde calidad y tarda un suspiro.
    ///
    /// Los que no tengan un corte claro se dejan como están y se listan al final: cortar a ojo
    /// partiría una escena por la mitad.
    /// </summary>
    private async void OnPartirSegmentos(object sender, RoutedEventArgs e)
    {
        var candidatas = FilasPartibles();
        if (candidatas.Count == 0 || _catalogoCargado == null) return;

        int trozos = candidatas.Sum(f => f.Res.Episodio!.TitulosSalida.Count);
        if (!await Dialogo.Confirmar(Ventana, Textos.Instancia.OrganizarPartirTitulo,
                string.Format(Textos.Instancia.OrganizarPartirMensaje, candidatas.Count, trozos),
                Textos.Instancia.OrganizarPartirBoton, Textos.Instancia.Cancelar))
            return;

        btnPartirSegmentos.IsEnabled = false;
        var plantilla = new LibraryTemplate(txtPlantilla.Text);
        int hechos = 0;
        var sinCorte = new List<string>();

        foreach (var fila in candidatas)
        {
            var ruta = fila.RutaActual;
            var ep = fila.Res.Episodio!;
            int n = ep.TitulosSalida.Count;
            Escribir(string.Format(Textos.Instancia.OrganizarLogPartiendo, Path.GetFileName(ruta), n));
            try
            {
                var duracion = await SegmentSplitRunner.DuracionAsync(ruta);
                var negros = await SegmentSplitRunner.DetectarNegrosAsync(ruta);
                var plan = SegmentSplitter.Planificar(duracion, n, negros);
                if (!plan.Fiable)
                {
                    sinCorte.Add(Path.GetFileName(ruta));
                    Escribir(string.Format(Textos.Instancia.OrganizarLogSinCorteClaro, plan.Motivo));
                    continue;
                }

                // Se escriben con nombre temporal y solo al final se dejan con el suyo: si algo
                // falla a medias, no queda una mezcla de trozos buenos con nombres definitivos.
                var carpeta = Path.GetDirectoryName(ruta)!;
                var ext = Path.GetExtension(ruta);
                var salidas = new List<(string tmp, string final)>();
                bool todo = true;
                for (int i = 0; i < plan.Trozos.Count; i++)
                {
                    var seg = SegmentSplitter.Letra(i);
                    var nombre = plantilla.Render(_catalogoCargado, ep, fila.Res.Archivo.ConSegmento(seg))
                                 ?? $"{Path.GetFileNameWithoutExtension(ruta)}{seg}{ext}";
                    var tmp = Path.Combine(carpeta, $"~part{i}_{Guid.NewGuid():N}{ext}");
                    if (!await SegmentSplitRunner.ExtraerAsync(ruta, tmp, plan.Trozos[i]))
                    { todo = false; break; }
                    salidas.Add((tmp, Path.Combine(carpeta, nombre)));
                }

                if (!todo)
                {
                    foreach (var s in salidas) try { File.Delete(s.tmp); } catch { }
                    sinCorte.Add(Path.GetFileName(ruta));
                    continue;
                }

                // El original a la papelera ANTES de renombrar: uno de los trozos puede querer
                // llamarse igual que él, y entonces el destino estaría ocupado.
                PapeleraApp.Enviar(ruta);
                foreach (var s in salidas)
                {
                    try { if (File.Exists(s.final)) File.Delete(s.final); } catch { }
                    File.Move(s.tmp, s.final);
                }
                _filas.Remove(fila);
                hechos++;
            }
            catch (Exception ex)
            {
                sinCorte.Add(Path.GetFileName(ruta));
                Escribir(string.Format(Textos.Instancia.OrganizarLogNoSePudoPartir, ex.Message));
            }
        }

        ActualizarContadores();
        // La lista de los que se quedaron sin cortar se monta aparte —cinco nombres y unos
        // puntos suspensivos si hay más— para que la frase entera quepa en una sola clave.
        var lista = string.Join(", ", sinCorte.Take(5)) + (sinCorte.Count > 5 ? "…" : "");
        Escribir(sinCorte.Count == 0
            ? string.Format(Textos.Instancia.OrganizarLogPartidosOk, hechos)
            : string.Format(Textos.Instancia.OrganizarLogPartidosConFallos,
                            hechos, sinCorte.Count, lista));
        btnPartirSegmentos.IsEnabled = FilasPartibles().Count > 0;
    }

    private static OrganizarRow? FilaDe(object sender) =>
        (sender as Control)?.DataContext as OrganizarRow;

    /// <summary>«Enviar este a la Papelera»: manda a la Papelera ESTE fichero (la copia repetida).</summary>
    private async void OnBorrarEste(object sender, RoutedEventArgs e)
    {
        if (FilaDe(sender) is not { } fila) return;
        await EnviarRepetidoAPapelera(fila, fila.RutaActual, esOtro: false);
    }

    /// <summary>«Enviar el otro a la Papelera»: manda el fichero rival y deja esta fila como la copia buena.</summary>
    private async void OnBorrarOtro(object sender, RoutedEventArgs e)
    {
        if (FilaDe(sender) is not { } fila) return;
        if (string.IsNullOrEmpty(fila.Res.RutaPareja)) return;
        await EnviarRepetidoAPapelera(fila, fila.Res.RutaPareja!, esOtro: true);
    }

    private void OnAbrirCarpetaEste(object sender, RoutedEventArgs e)
    {
        if (FilaDe(sender) is { } fila) AbrirEnCarpeta(fila.RutaActual);
    }

    private void OnAbrirCarpetaOtro(object sender, RoutedEventArgs e)
    {
        if (FilaDe(sender) is { } fila && !string.IsNullOrEmpty(fila.Res.RutaPareja))
            AbrirEnCarpeta(fila.Res.RutaPareja!);
    }

    private static void AbrirEnCarpeta(string ruta)
    {
        try
        {
            // Por el ayudante: explorer.exe no existe fuera de Windows y esto no hacía nada
            // ni en Linux ni en macOS.
            EnElGestorDeArchivos.Ensenar(ruta);
        }
        catch { /* si el fichero ya no está, no pasa nada: el usuario ve la carpeta o un aviso del SO */ }
    }

    /// <summary>
    /// Fichero repetido (#128): envía a la Papelera de la app uno de los dos ficheros implicados
    /// —el de la fila (<paramref name="esOtro"/>=false) o su pareja (=true)— y deja la lista
    /// coherente. Nunca borra nada sin confirmar; Ctrl+Z lo restaura.
    /// </summary>
    private async Task EnviarRepetidoAPapelera(OrganizarRow fila, string ruta, bool esOtro)
    {
        var nombre = System.IO.Path.GetFileName(ruta);
        var quien = esOtro
            ? Textos.Instancia.OrganizarPapeleraOtro
            : Textos.Instancia.OrganizarPapeleraEste;
        if (!await Dialogo.Confirmar(Ventana, Textos.Instancia.OrganizarPapeleraTitulo,
                string.Format(Textos.Instancia.OrganizarPapeleraPregunta, quien, nombre),
                Textos.Instancia.OrganizarPapeleraTitulo, Textos.Instancia.Cancelar))
            return;

        if (PapeleraApp.Enviar(ruta) == null)
        {
            await Dialogo.Aviso(Ventana, Textos.Instancia.OrganizarPapeleraFalloTitulo,
                Textos.Instancia.OrganizarPapeleraFallo);
            return;
        }

        if (esOtro)
        {
            // Se fue el «ganador»: quita su fila si estaba en la lista y esta pasa a ser la copia buena.
            var otra = _filas.FirstOrDefault(f =>
                string.Equals(f.RutaActual, ruta, StringComparison.OrdinalIgnoreCase));
            if (otra != null) _filas.Remove(otra);
            fila.MarcarRecuperadaDeDuplicado();
            Escribir(string.Format(Textos.Instancia.OrganizarLogOtroALaPapelera, nombre, fila.Original));
        }
        else
        {
            _filas.Remove(fila);
            Escribir(string.Format(Textos.Instancia.OrganizarLogRepetidaALaPapelera, nombre));
        }
        ActualizarContadores();
    }

    /// <summary>Ctrl+Z: restaura el último fichero enviado a la papelera de la app a su sitio.</summary>
    private void DeshacerBorrado()
    {
        if (!PapeleraApp.PuedeDeshacer) return;
        var nombre = PapeleraApp.DeshacerUltimo();
        Escribir(nombre != null
            ? string.Format(Textos.Instancia.OrganizarLogRestaurado, nombre)
            : Textos.Instancia.OrganizarLogNoSeRestauro);
    }

    /// <summary>
    /// Apunta que este fichero trae TAMBIÉN una historia de otro episodio. Es el caso raro —un
    /// fichero que no encaja en ningún episodio—, así que el nombre lo dice con el código
    /// compuesto («E1b+2b») en vez de disimularlo detrás de uno de los dos.
    /// </summary>
    private async Task AnadirHistoriaDeOtroEpisodio()
    {
        if (tabla.SelectedItem is not OrganizarRow fila || _catalogoCargado == null) return;
        if (fila.Res.Episodio == null)
        {
            await Aviso(Textos.Instancia.OrganizarElegirEpisodioPrincipal);
            return;
        }

        var win = new Catalogo(_catalogoCargado, fila.Res.Archivo.TituloNombre, modoElegir: true)
        { };
        if (!await win.ShowDialog<bool>(Ventana!) || win.Elegido is not { } ep) return;

        fila.AnadirHistoria(ep, win.SegElegido);
        ActualizarContadores();
        Escribir(string.Format(Textos.Instancia.OrganizarLogHistoriaAnadida,
                               fila.Original, $"{ep.Num}{win.SegElegido}"));
    }

    /// <summary>
    /// «Este fichero ya está bien; no lo toques.» Y que no haya que repetirlo: la decisión se
    /// apunta en el CATÁLOGO, así que al reanalizar la fila sale en verde en vez de volver a
    /// pedir que la despaches.
    ///
    /// El caso real son los capítulos especiales que SÍ son de la serie pero no aparecen en
    /// ningún anexo, así que no están en la lista de episodios y sin esto son conflicto eterno.
    /// Va al JSON del catálogo —no a los ajustes de la app— para que la decisión viaje con él.
    /// </summary>
    private void OnDejarComoEsta(object sender, RoutedEventArgs e)
    {
        if (tabla.SelectedItem is not OrganizarRow fila) return;
        DejarComoEsta(fila);
        ActualizarContadores();
        RecargarTrasDejar();
    }

    private void DejarComoEsta(OrganizarRow fila)
    {
        DejarComoEstaEnPantalla(fila);
        Apuntar(new[] { Path.GetFileName(fila.RutaActual) });
    }

    /// <summary>
    /// Pone la fila en verde. Solo toca lo que hay en pantalla: apuntarlo en el
    /// catálogo es otra cosa y va aparte, para que un lote pueda hacerlo de una.
    /// </summary>
    private void DejarComoEstaEnPantalla(OrganizarRow fila)
    {
        fila.Res.Estado = ReindexEstado.Limpio;
        fila.Res.Confianza = ReindexConfianza.Alta;
        fila.Res.Episodio = null;
        fila.Res.Motivo = Textos.Instancia.OrganizarMotivoDejadoComoEstaba;
        fila.Res.Alternativas = Array.Empty<ReindexCandidato>();
        fila.Recalcular();
    }

    /// <summary>
    /// Apunta en el catálogo los ficheros que no hay que volver a preguntar, con
    /// UNA sola escritura. No recarga el catálogo: eso lo hace
    /// <see cref="RecargarTrasDejar"/> una vez al final.
    /// </summary>
    private void Apuntar(IEnumerable<string> nombres)
    {
        // Sin catálogo elegido no hay dónde apuntarlo: las filas quedan en verde para esta
        // sesión y ya está. No es un error que merezca un aviso.
        if (_catalogoElegido == null) return;

        var lista = nombres.ToList();
        try
        {
            int n = ReindexCatalog.AnadirADejarComoEsta(_catalogoElegido.Ruta, lista);
            if (n == 0) return;
            _hayQueRecargarCatalogo = true;
            Escribir(lista.Count == 1
                ? string.Format(Textos.Instancia.OrganizarLogQuedaComoEsta, lista[0])
                : string.Format(Textos.Instancia.OrganizarLogQuedanComoEstan, n));
        }
        catch (Exception ex)
        {
            Escribir(string.Format(Textos.Instancia.OrganizarLogQuedaComoEstaSinApuntar,
                                   lista.Count == 1 ? lista[0] : $"{lista.Count}", ex.Message));
        }
    }

    /// <summary>
    /// Cuántas filas están atascadas por lo mismo que cada una. Se cuenta de una
    /// pasada por causa y no fila contra fila: con 1400 ficheros, preguntarle a
    /// cada una por todas las demás son dos millones de comparaciones cada vez
    /// que se refresca la tabla.
    /// </summary>
    private void ContarLasIguales()
    {
        var cuantas = new Dictionary<CausaDeConflicto.Causa, int>();
        foreach (var f in _filas)
        {
            var c = CausaDeConflicto.DeQueVa(f.Res);
            if (!CausaDeConflicto.SeDecideEnGrupo(c)) continue;
            cuantas[c] = cuantas.TryGetValue(c, out var n) ? n + 1 : 1;
        }

        var confirmables = new Dictionary<CausaDeConflicto.Causa, int>();
        foreach (var f in _filas)
        {
            var c = CausaDeConflicto.DeQueVa(f.Res);
            if (!CausaDeConflicto.SeConfirmaEnGrupo(c)) continue;
            confirmables[c] = confirmables.TryGetValue(c, out var n) ? n + 1 : 1;
        }

        foreach (var f in _filas)
        {
            var c = CausaDeConflicto.DeQueVa(f.Res);
            // Menos ella misma: el botón habla de «las OTRAS».
            f.Iguales = CausaDeConflicto.SeDecideEnGrupo(c) && cuantas.TryGetValue(c, out var n)
                ? n - 1 : 0;
            f.Confirmables = CausaDeConflicto.SeConfirmaEnGrupo(c) && confirmables.TryGetValue(c, out var m)
                ? m - 1 : 0;
        }
    }

    private bool _hayQueRecargarCatalogo;

    /// <summary>El catálogo en memoria es otro objeto: se recarga para que lo apuntado valga ya.</summary>
    private void RecargarTrasDejar()
    {
        if (!_hayQueRecargarCatalogo) return;
        _hayQueRecargarCatalogo = false;
        CargarCatalogoElegido();
    }

    /// <summary>
    /// La misma decisión —«déjalo como está»— para todas las filas atascadas por
    /// exactamente la misma causa.
    ///
    /// <para>
    /// Medido en una biblioteca de 1411 ficheros: de las 27 filas que pedían mano,
    /// 16 eran la misma cosa dicha dieciséis veces. Contestar dieciséis veces lo
    /// mismo no es revisar, es teclear — y lo que se teclea sin mirar deja de ser
    /// una decisión.
    /// </para>
    /// <para>
    /// Solo se ofrece para las causas con UNA respuesta buena para todas
    /// (<see cref="CausaDeConflicto.SeDecideEnGrupo"/>). Dos ficheros peleando por
    /// el mismo episodio comparten causa y NO comparten respuesta: ahí cada pareja
    /// tiene su propio ganador y resolverlas juntas sería tirar una moneda.
    /// </para>
    /// </summary>
    private void OnDejarTodasLasIguales(object sender, RoutedEventArgs e)
    {
        if (tabla.SelectedItem is not OrganizarRow fila) return;

        // La de delante también: se decide para el grupo entero, ella incluida.
        var grupo = CausaDeConflicto.Companeras(_filas.Select(f => f.Res), fila.Res).ToHashSet();
        if (grupo.Count == 0) return;

        var afectadas = _filas.Where(f => f.Res == fila.Res || grupo.Contains(f.Res)).ToList();
        foreach (var f in afectadas) DejarComoEstaEnPantalla(f);

        // El catálogo se escribe UNA vez para todo el lote. Apuntarlas de una en
        // una eran tantos ciclos de leer-parsear-reescribir como filas: medido,
        // 37 ms cada uno sobre un catálogo real, con la ventana muerta mientras.
        Apuntar(afectadas.Select(f => Path.GetFileName(f.RutaActual)));

        ActualizarContadores();
        RecargarTrasDejar();
        Escribir(string.Format(Textos.Instancia.OrganizarLogDejadasIguales, afectadas.Count));
    }

    /// <summary>
    /// Confirma de una todos los especiales que casaron sin margen de duda.
    ///
    /// <para>
    /// Un especial nace en «revisar» a propósito: solo una persona lo sube a
    /// seguro, porque un especial mal asignado es un fichero renombrado con el
    /// nombre de otro. Pero cuando dieciséis casan al 1,00 contra dieciséis
    /// entradas distintas, contestar dieciséis veces no es revisar.
    /// </para>
    /// <para>
    /// Los que casaron flojo se quedan fuera y siguen pidiendo mano. Esos son
    /// justo los que hay que mirar, y meterlos en el mismo clic sería tapar la
    /// única duda real con quince certezas.
    /// </para>
    /// </summary>
    private void OnConfirmarTodosLosIguales(object sender, RoutedEventArgs e)
    {
        if (tabla.SelectedItem is not OrganizarRow fila) return;

        var grupo = CausaDeConflicto.CompanerasParaConfirmar(_filas.Select(f => f.Res), fila.Res).ToHashSet();
        var afectadas = _filas.Where(f => f.Res == fila.Res || grupo.Contains(f.Res)).ToList();

        foreach (var f in afectadas)
        {
            if (f.Res.Episodio is not { } ep) continue;
            f.Res.Confianza = ReindexConfianza.Alta;
            f.Recalcular();
            RecordarDecision(f, ep);
        }

        ActualizarContadores();
        Escribir(string.Format(Textos.Instancia.OrganizarLogConfirmadosIguales, afectadas.Count));
    }

    private void RecordarDecision(OrganizarRow fila, CatalogEpisode ep, string? seg = null)
    {
        // SE PREGUNTA A LA CASILLA. Antes no: «Recordar esta decisión» se pintaba, se podía
        // desmarcar y daba igual — la decisión se guardaba siempre. Se comprueba aquí y no en
        // los tres sitios que llaman, para que no se pueda olvidar en el cuarto.
        if (!fila.RecordarDecisionActiva) return;

        _decisiones[fila.Res.Archivo.Fingerprint] = new ReindexOverride
        {
            Num = ep.Num,
            Seg = seg,
            Temporada = ep.Temporada,
            Serie = _catalogoCargado?.Serie ?? "",
            Origen = "usuario",
            FechaDecision = DateTime.Now.ToString("yyyy-MM-dd"),
            NombreOriginal = fila.Original,
        };
        try { ReindexStore.GuardarDecisiones(_decisiones); }
        catch (Exception ex)
        { Escribir(string.Format(Textos.Instancia.OrganizarLogNoSeGuardoDecision, ex.Message)); }
    }

    /// <summary>Triaje por teclado: Enter abre el resolutor, 1/2 eligen candidato.</summary>
    private void OnTablaKeyDown(object sender, KeyEventArgs e)
    {
        if (tabla.SelectedItem is not OrganizarRow fila) return;

        if (e.Key is Key.D1 or Key.NumPad1 or Key.D2 or Key.NumPad2)
        {
            int idx = e.Key is Key.D1 or Key.NumPad1 ? 0 : 1;
            if (fila.Res.Alternativas.Count > idx)
            {
                var ep = fila.Res.Alternativas[idx].Episodio;
                fila.ElegirEpisodio(ep);
                RecordarDecision(fila, ep);
                ActualizarContadores();
                e.Handled = true;
            }
        }
    }

    // ─────────────────────────── aplicar ───────────────────────────

    // OJO en ambos: la casilla de la cabecera nace con IsChecked="True", así que su Checked
    // dispara DURANTE InitializeComponent, cuando el resto de controles aún no existe.
    // Sin la guarda, la página revienta al construirse — se aprendió a las malas.
    private void OnMarcarFila(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        ActualizarContadores();
    }

    /// <summary>La casilla de la cabecera marca o desmarca todos los listos de golpe.</summary>
    private void OnMarcarTodos(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (sender is not CheckBox chk) return;
        bool valor = chk.IsChecked == true;
        foreach (var f in _filas.Where(f => f.ListoParaAplicar)) f.Marcado = valor;
        ActualizarContadores();
    }

    private void PedirConfirmacion()
    {
        var listos = _filas.Where(f => f.ListoParaAplicar && f.Marcado).ToList();
        if (listos.Count == 0) return;

        int dudas = _filas.Count(f => f.EsDuda);
        int desmarcados = _filas.Count(f => f.ListoParaAplicar && !f.Marcado);

        lblConfSeRenombra.Text = listos.Count == 1
            ? Textos.Instancia.OrganizarConfirmarUno
            : string.Format(Textos.Instancia.OrganizarConfirmarVarios, listos.Count);

        if (dudas > 0 || desmarcados > 0)
        {
            // Contar tambien lo desmarcado a proposito: el miedo de «aplicar» es no saber
            // qué toca, y este cuadro existe para que no quede nada sin contar.
            var trozos = new List<string>();
            if (dudas > 0)
                trozos.Add(dudas == 1
                    ? Textos.Instancia.OrganizarConfirmarUnaDuda
                    : string.Format(Textos.Instancia.OrganizarConfirmarDudas, dudas));
            if (desmarcados > 0)
                trozos.Add(desmarcados == 1
                    ? Textos.Instancia.OrganizarConfirmarUnDesmarcado
                    : string.Format(Textos.Instancia.OrganizarConfirmarDesmarcados, desmarcados));
            lblConfNoSeToca.Text = string.Format(Textos.Instancia.OrganizarConfirmarNoSeToca,
                string.Join(Textos.Instancia.OrganizarConfirmarY, trozos));
            filaNoSeToca.IsVisible = true;
        }
        else filaNoSeToca.IsVisible = false;

        overlayConfirmar.IsVisible = true;
    }

    private async void Aplicar()
    {
        var listos = _filas.Where(f => f.ListoParaAplicar && f.Marcado).ToList();
        if (listos.Count == 0) return;

        var ahora = DateTime.Now;
        var lote = new LoteJournal
        {
            Id = ahora.ToString("yyyyMMdd-HHmmss"),
            Fecha = ahora.ToString("yyyy-MM-dd"),
            Hora = ahora.ToString("HH:mm"),
            Serie = _catalogoCargado?.Serie ?? "",
            Carpeta = _raices.Count > 1 ? string.Join(" | ", _raices) : txtCarpeta.Text?.Trim() ?? "",
        };

        // Se resuelven los destinos ANTES de mover nada, para detectar colisiones sin
        // haber tocado el disco.
        var ocupados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var planeados = new List<(OrganizarRow fila, string destino)>();
        var companeros = new List<(string de, string a)>();
        foreach (var f in listos)
        {
            var carpeta = Path.GetDirectoryName(f.Res.Archivo.Path)!;
            var destino = Path.Combine(carpeta, f.NombreNuevo!);
            if (string.Equals(destino, f.Res.Archivo.Path, StringComparison.OrdinalIgnoreCase)) continue;
            if (ocupados.Contains(destino) || File.Exists(destino))
            {
                Escribir(string.Format(Textos.Instancia.OrganizarLogSeOmite, f.Original, f.NombreNuevo));
                continue;
            }
            ocupados.Add(destino);
            planeados.Add((f, destino));
            lote.Movimientos.Add(new MovimientoJournal { De = f.Res.Archivo.Path, A = destino });

            // Sus compañeros (.nfo, .srt…) viajan con él: un .nfo con el nombre viejo queda
            // huérfano y el reproductor de biblioteca deja de asociarlo. Van al MISMO diario,
            // así que «Deshacer» también los devuelve.
            try
            {
                var vecinos = Directory.EnumerateFiles(carpeta);
                foreach (var (de, a) in SidecarPlanner.Planear(f.Res.Archivo.Path, destino, vecinos))
                {
                    if (ocupados.Contains(a) || File.Exists(a)) continue;
                    ocupados.Add(a);
                    companeros.Add((de, a));
                    lote.Movimientos.Add(new MovimientoJournal { De = de, A = a });
                }
            }
            catch { /* una carpeta ilegible no impide renombrar el vídeo */ }
        }

        if (planeados.Count == 0) { Aviso(Textos.Instancia.OrganizarNadaQueRenombrar); return; }

        // El diario va a disco ANTES del primer renombrado: si esto se corta a la mitad,
        // el «deshacer» sigue existiendo.
        try { ReindexStore.EscribirJournal(lote); }
        catch (Exception ex)
        {
            await Aviso(string.Format(Textos.Instancia.OrganizarNoSeGuardoRegistro, ex.Message));
            return;
        }

        // Los movimientos van FUERA del hilo de interfaz: 462 renombrados en OneDrive
        // tardan, y con la ventana congelada parecía que aplicar no hacía nada.
        btnAplicar.IsEnabled = btnSimular.IsEnabled = false;
        lblEstadoOrg.Text = string.Format(Textos.Instancia.OrganizarRenombrando, planeados.Count);

        var companerosMovidos = 0;
        var resultados = await Task.Run(() =>
        {
            var lista = new List<(OrganizarRow fila, string? error)>();
            foreach (var (fila, destino) in planeados)
            {
                try { File.Move(fila.Res.Archivo.Path, destino); lista.Add((fila, null)); }
                catch (Exception ex) { lista.Add((fila, ex.Message)); }
            }
            foreach (var (de, a) in companeros)
                try { File.Move(de, a); companerosMovidos++; } catch { /* se cuenta abajo */ }
            return lista;
        });

        int hechos = 0, fallos = 0;
        foreach (var (fila, error) in resultados)
        {
            if (error == null)
            {
                fila.Aplicado = true;
                hechos++;
                // La marca se va con el fichero: si no, aplicar borraría de la cola justo
                // lo que estabas arreglando, que es lo contrario de lo que la cola sirve.
                if (fila.Apartada) _revision.Renombrado(fila.Res.Archivo.Path, fila.RutaActual);
            }
            else
            {
                fallos++;
                Escribir(string.Format(Textos.Instancia.OrganizarLogNoSeRenombro, fila.Original, error));
            }
        }
        btnAplicar.IsEnabled = btnSimular.IsEnabled = true;

        if (resultados.Any(r => r.error == null && r.fila.Apartada)) GuardarRevision();

        _ultimoLote = lote;
        RefrescarUltimoLote();
        ActualizarContadores();
        // Y se rehace el filtro: lo aplicado ya cuenta como limpio, así que con el chip de
        // «corregidos» puesto las filas hechas tienen que salir de la vista solas.
        AplicarFiltro();

        var extra = companerosMovidos > 0
            ? string.Format(Textos.Instancia.OrganizarAplicadoCompaneros, companerosMovidos) : "";
        lblBannerAplicado.Text = fallos == 0
            ? string.Format(Textos.Instancia.OrganizarAplicadoOk, hechos, extra)
            : string.Format(Textos.Instancia.OrganizarAplicadoConFallos, hechos, extra, fallos);
        bannerAplicado.IsVisible = true;
        Escribir(lblBannerAplicado.Text);
    }

    /// <summary>
    /// Lleva cada capítulo curado a la carpeta de su temporada.
    ///
    /// <para>
    /// Se abre la simulación y se decide allí. Al volver, si algo se movió hay
    /// que re-analizar: la tabla que hay en pantalla apunta a rutas que ya no
    /// existen, y dejarla así convierte cada botón de la fila —reproducir,
    /// abrir carpeta, aplicar— en un error a la espera.
    /// </para>
    /// </summary>
    private async Task Reordenar()
    {
        var carpeta = txtCarpeta.Text?.Trim() ?? "";
        if (_catalogoCargado == null || _filas.Count == 0 || !Directory.Exists(carpeta))
        {
            Escribir(Textos.Instancia.ReordenarSinCatalogo);
            return;
        }

        var v = new Reordenar(_filas.Select(f => f.Res).ToList(),
                              _raices.Count > 0 ? _raices : [carpeta], SettingsStore.Load())
        { };
        await v.ShowDialog(Ventana!);

        if (v.MovioAlgo) Simular();
    }

    private void RefrescarUltimoLote()
    {
        _ultimoLote ??= ReindexStore.UltimoLote();
        btnDeshacer.IsEnabled = _ultimoLote is { Movimientos.Count: > 0 };
        lblDeshacer.Text = _ultimoLote is { Movimientos.Count: > 0 }
            ? _ultimoLote.Etiqueta
            : Textos.Instancia.OrganizarDeshacerLote;
    }

    private void DeshacerUltimoLote()
    {
        if (_ultimoLote == null) return;

        var (devueltos, fallidos) = ReindexStore.Deshacer(_ultimoLote);
        Escribir(fallidos == 0
            ? string.Format(Textos.Instancia.OrganizarLogLoteDeshecho, devueltos)
            : string.Format(Textos.Instancia.OrganizarLogLoteDeshechoConFallos, devueltos, fallidos));

        var lote = _ultimoLote;

        // La marca de revisión sigue al fichero también hacia atrás: al deshacer, el fichero
        // recupera su nombre anterior y el apartado apuntaría a uno que ya no existe. Se
        // comprueba en disco cuál de los dos nombres está, porque deshacer puede fallar a
        // medias y entonces cada fichero está en un sitio distinto.
        bool tocada = false;
        foreach (var m in lote.Movimientos)
            if (_revision.Tiene(m.A) && File.Exists(m.De))
            { _revision.Renombrado(m.A, m.De); tocada = true; }
        if (tocada) GuardarRevision();

        ReindexStore.OlvidarLote(_ultimoLote);
        _ultimoLote = null;
        bannerAplicado.IsVisible = false;
        RefrescarUltimoLote();

        // Deshacer NO te saca del contexto. Si la tabla está a la vista, las filas del lote
        // vuelven de «Hecho» a su estado anterior EN EL SITIO — con su casilla y su
        // propuesta intactas, listas para re-aplicar si era eso lo que se quería.
        if (vistaRevision.IsVisible && _filas.Count > 0)
        {
            var deshechos = new HashSet<string>(
                lote.Movimientos.Select(m => m.De), StringComparer.OrdinalIgnoreCase);
            foreach (var f in _filas)
                if (f.Aplicado && deshechos.Contains(f.Res.Archivo.Path))
                    f.Aplicado = false;
            ActualizarContadores();

            // La lista de disco vuelve a los nombres de antes; se refresca sin tocar la vista
            try
            {
                _ficherosTodos = LibraryScan.Escanear(_raices, Engine.VideoExtensions);
                _ficheros = LibraryScan.SinTemporadas(_raices, _ficherosTodos, _temporadasApartadas);
            }
            catch { /* si la carpeta no se puede releer, la próxima simulación lo dirá */ }
        }
        else RevisarCarpeta();   // desde la pantalla de inicio, solo refrescar el recuento
    }

    /// <summary>
    /// Abre el reproductor, avisando antes si el fichero solo está en la nube.
    ///
    /// <para>
    /// Medido: leer <b>un mega</b> de un fichero de 65 MB que solo está en
    /// OneDrive bloquea más de cinco minutos y no termina. Windows lo recupera al
    /// abrirlo y no hay forma de asomarse — así que abrir el reproductor para
    /// comprobar de qué episodio es se lo bajaba entero, sin avisar y con el disco
    /// justo. Verificar cincuenta ficheros así es bajarse la temporada.
    /// </para>
    /// <para>
    /// No se prohíbe: se dice el tamaño y de qué nube es, y se ofrece la salida
    /// —verlo en su web, que todas la traen—. Prohibirlo sería decidir por quien
    /// a lo mejor sí quiere el fichero aquí.
    /// </para>
    /// <para>
    /// Reproductor INTEGRADO en modo focus, no una ventana del sistema: la pregunta
    /// es «¿qué capítulo es?» y la respuesta debe estar a un Esc de distancia.
    /// </para>
    /// </summary>
    private async Task ReproducirFila(OrganizarRow? fila)
    {
        if (fila == null || !File.Exists(fila.RutaActual)) return;

        if (Nube.EsMarcador(fila.RutaActual))
        {
            var duena = Rutas.NubesDelEquipo.DuenaDe(fila.RutaActual);
            long bytes = 0;
            try { bytes = new FileInfo(fila.RutaActual).Length; } catch { }

            var mensaje = string.Format(Textos.Instancia.OrganizarSoloEnLaNubeDetalle,
                duena?.Proveedor ?? Textos.Instancia.OrganizarSoloEnLaNubeGenerica,
                $"{bytes / 1048576.0:n0} MB");

            // Llevar a la WEB si su nube lo ofrece; y si no, al explorador, que es
            // donde está esa misma opción. Enseñar el fichero no responde la
            // pregunta —de qué episodio es— y desde el explorador aún quedan dos
            // pasos; la web lo abre y ahí se ve.
            bool hayWeb = Rutas.VerEnLaNube.SePuede(fila.RutaActual);

            if (!await Dialogo.Confirmar(Ventana,
                    Textos.Instancia.OrganizarSoloEnLaNubeTitulo, mensaje,
                    Textos.Instancia.OrganizarDescargarYVer,
                    hayWeb ? Textos.Instancia.OrganizarVerloEnLaWeb
                           : Textos.Instancia.OrganizarVerloEnLaNube))
            {
                // Si el verbo falla al invocarse -el sincronizador puede estar caído-
                // no se queda en nada: el explorador sigue siendo una respuesta.
                if (!hayWeb || !Rutas.VerEnLaNube.Abrir(fila.RutaActual))
                    AbrirCarpetaDe(fila.RutaActual);
                return;
            }
        }

        await new Reproductor(fila.RutaActual).ShowDialog(Ventana!);
    }

    /// <summary>
    /// Abre el explorador con el fichero ya seleccionado. No lo abre: seleccionarlo no
    /// descarga nada, así que sirve igual para los que están solo en la nube.
    /// </summary>
    private void AbrirUbicacion(OrganizarRow? fila)
    {
        if (fila != null) AbrirCarpetaDe(fila.RutaActual);
    }

    private void AbrirCarpetaDe(string ruta)
    {
        try
        {
            if (File.Exists(ruta))
                EnElGestorDeArchivos.Ensenar(ruta);
            else
            {
                // Si el fichero ya no está (renombrado fuera, movido), al menos la carpeta
                var carpeta = Path.GetDirectoryName(ruta);
                if (Directory.Exists(carpeta))
                    EnElGestorDeArchivos.Abrir(carpeta);
            }
        }
        catch (Exception ex)
        { Escribir(string.Format(Textos.Instancia.OrganizarLogNoSeAbrioUbicacion, ex.Message)); }
    }

    /// <summary>
    /// «Partirlo en dos»: lo lleva a Recortes con un corte ya puesto por la mitad. No se
    /// sabe dónde acaba la primera historia —eso lo decide quien mira—, pero llegar con la
    /// junta puesta y arrastrarla es otra cosa que llegar a una pista en blanco.
    /// </summary>
    private void OnPartirEnDos(object remitente, RoutedEventArgs e)
    {
        if (tabla.SelectedItem is not OrganizarRow fila || !File.Exists(fila.RutaActual)) return;
        AbrirEnRecortes?.Invoke(fila.RutaActual, true);
    }

    private async Task AbrirMemoria()
    {
        if (_decisiones.Count == 0) { Aviso(Textos.Instancia.OrganizarSinDecisiones); return; }

        var r = await Dialogo.Confirmar(Ventana, Textos.Instancia.OrganizarMemoriaTitulo,
            string.Format(Textos.Instancia.OrganizarMemoriaPregunta, _decisiones.Count));
        if (!r) return;

        _decisiones.Clear();
        ReindexStore.OlvidarDecisiones();
        Escribir(Textos.Instancia.OrganizarLogMemoriaVaciada);
    }

    // ─────────────────────────── varios ───────────────────────────

    private void ActualizarEstado()
    {
        bool puede = _catalogoCargado != null && _ficheros.Length > 0;
        btnSimular.IsEnabled = btnSimularGrande.IsEnabled = puede;

        if (_filas.Count > 0) { ActualizarContadores(); return; }

        lblEstadoOrg.Text = (_catalogoCargado, _ficheros.Length) switch
        {
            (null, _) => Textos.Instancia.OrganizarImportaCatalogo,
            (_, 0) => Textos.Instancia.OrganizarElegirCarpetaVideos,
            var (c, n) => string.Format(Textos.Instancia.OrganizarCatalogoListo, c!.Serie, n),
        };
    }

    private void Escribir(string linea) => Log?.Invoke(linea);

    /// <summary>
    /// Al portapapeles. En WPF era <c>Clipboard.SetText</c>, estático y síncrono; aquí
    /// cuelga de la ventana y devuelve una tarea.
    /// </summary>
    private async Task CopiarAlPortapapeles(string texto)
    {
        if (Ventana?.Clipboard is not { } portapapeles) return;
        var datos = new DataTransfer();
        datos.Add(DataTransferItem.CreateText(texto));
        await portapapeles.SetDataAsync(datos);
    }

    /// <summary>
    /// Dudosos que no se llegaron a sondear porque el vídeo está solo en la nube. Sale en
    /// el resumen, no en el registro: el panel del registro va plegado, así que contarlo
    /// solo ahí es no contarlo.
    /// </summary>
    private int _dudososEnNube;

    private async Task Aviso(string mensaje)
    {
        Escribir(mensaje);
        await Dialogo.Aviso(Ventana, Textos.Instancia.OrganizarTitulo, mensaje);
    }

    // ═══════════════════════ Repaso de películas ═══════════════════════════
    //
    // Con la forma del repaso de series a propósito: mismos chips con recuento,
    // misma rejilla, misma barra de aplicar, y casilla por fila. Lo que da
    // confianza es reconocer la pantalla y poder decidir fila a fila; la primera
    // versión aplicaba las once o ninguna, y eso es lo que la hacía sospechosa.

    private readonly ObservableCollection<PeliculaFila> _pelis = new();
    private List<PlanDePeliculas.Paso> _planPelis = new();

    /// <summary>Lo que dijo TMDb de cada fichero, por ruta. Vacío hasta que se pida.</summary>
    private readonly Dictionary<string, IdentificacionDePelicula.Veredicto> _veredictos =
        new(StringComparer.OrdinalIgnoreCase);

    private Mudanza.Parte? _hechoPelis;

    /// <summary>Las candidatas que devolvió TMDb por fichero, para poder elegir a mano.</summary>
    private readonly Dictionary<string, IReadOnlyList<Tmdb.Candidato>> _candidatas =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lo que el usuario ha decidido, y que manda sobre la cascada.</summary>
    private readonly DecisionesDePelicula _decididas =
        DecisionesDePelicula.Abrir(DecisionesDePelicula.Predeterminada());

    /// <summary>
    /// «Analizar» en modo Películas: monta la simulación y pasa a la revisión. No
    /// toca ni un fichero — para eso está el botón de aplicar, y con las filas
    /// marcadas una a una.
    /// </summary>
    private void AnalizarPeliculas()
    {
        _veredictos.Clear();
        _candidatas.Clear();
        _hechoPelis = null;
        bandaPelis.IsVisible = false;
        btnDeshacerPelis.IsVisible = false;
        lblPiePelis.Text = "";

        foreach (var chip in new[] { chipColocan, chipRenombran, chipMirar, chipQuietas })
            chip.IsChecked = false;

        RecalcularPeliculas();
        MostrarRevision();
        Escribir(string.Format(Textos.Instancia.PeliculasResumen, PlanDePeliculas.Cuantos(_planPelis)));
    }

    private void RecalcularPeliculas()
    {
        var raiz = CarpetaActual();
        _planPelis = PlanDePeliculas.Montar(_ficheros, raiz, identificada: FichaIdentificada);

        _pelis.Clear();
        foreach (var paso in _planPelis)
            _pelis.Add(new PeliculaFila
            {
                Paso = paso,
                Raiz = raiz,
                Veredicto = _veredictos.TryGetValue(paso.Origen, out var v) ? v : null,
                Candidatos = _candidatas.TryGetValue(paso.Origen, out var cs)
                    ? cs : Array.Empty<Tmdb.Candidato>(),
            });

        PintarPeliculas();
    }

    /// <summary>
    /// La ficha que va a usar el plan para este fichero: la de TMDb solo si se pudo
    /// identificar con seguridad. Una duda se enseña en la columna «Por qué» y no
    /// entra en la propuesta.
    /// </summary>
    private TituloDePelicula.Ficha? FichaIdentificada(string origen)
        => _veredictos.TryGetValue(origen, out var v) && v.SePuedeAplicar
            ? IdentificacionDePelicula.Propuesta(v)
            : null;

    private void PintarPeliculas()
    {
        int colocan = _pelis.Count(x => x.Paso.Motivo == PlanDePeliculas.Porque.Va);
        int renombran = _pelis.Count(x => x.Paso.Motivo == PlanDePeliculas.Porque.EnColeccion);
        int mirar = _pelis.Count(x => x.Paso.Motivo is PlanDePeliculas.Porque.Ocupado
                                                    or PlanDePeliculas.Porque.SinTitulo);
        int quietas = _pelis.Count - colocan - renombran - mirar;

        runColocan.Text = string.Format(Textos.Instancia.PeliculasChipColocan, colocan);
        runRenombran.Text = string.Format(Textos.Instancia.PeliculasChipRenombran, renombran);
        runMirar.Text = string.Format(Textos.Instancia.PeliculasChipMirar, mirar);
        runQuietas.Text = string.Format(Textos.Instancia.PeliculasChipQuietas, quietas);

        PintarRiesgoPeliculas();
        FiltrarPeliculas();
        PintarAplicarPeliculas();
        PintarIdentificar();
    }

    /// <summary>
    /// Ningún chip marcado = se ven todas. Es lo mismo que hacen los de series, y
    /// evita el estado tonto de «todos apagados, tabla vacía».
    /// </summary>
    private void FiltrarPeliculas()
    {
        var conColocan = chipColocan.IsChecked == true;
        var conRenombran = chipRenombran.IsChecked == true;
        var conMirar = chipMirar.IsChecked == true;
        var conQuietas = chipQuietas.IsChecked == true;

        bool ninguno = !conColocan && !conRenombran && !conMirar && !conQuietas;

        tablaPelis.ItemsSource = _pelis.Where(x => ninguno || x.Paso.Motivo switch
        {
            PlanDePeliculas.Porque.Va => conColocan,
            PlanDePeliculas.Porque.EnColeccion => conRenombran,
            PlanDePeliculas.Porque.Ocupado or PlanDePeliculas.Porque.SinTitulo => conMirar,
            _ => conQuietas,
        }).ToList();
    }

    private void PintarAplicarPeliculas()
    {
        // La casilla del encabezado nace marcada, y WPF dispara su evento DENTRO de
        // InitializeComponent -antes de que exista el resto de la fila de acciones-.
        // Sin esta guarda, construir la pantalla revienta con un nulo que no dice de
        // donde viene. Se comprueba el boton y no una bandera de «ya inicie» porque es
        // exactamente lo que falta.
        if (btnAplicarPelis is null) return;

        int marcadas = _pelis.Count(x => x.Entra);

        btnAplicarPelis.Content = marcadas > 0
            ? string.Format(Textos.Instancia.PeliculasAplicarMarcadas, marcadas)
            : Textos.Instancia.PeliculasBotonNada;
        btnAplicarPelis.IsEnabled = marcadas > 0 && _hechoPelis is null;
    }

    private void OnMarcarPelicula(object sender, RoutedEventArgs e) => PintarAplicarPeliculas();

    /// <summary>
    /// «Es esta»: la decisión del usuario sobre una película. Se guarda en el acto —no
    /// al cerrar— porque es una decisión suya y perderla por un cierre inesperado sería
    /// pedirle que la vuelva a tomar.
    /// </summary>
    private void OnElegirPelicula(object sender, RoutedEventArgs e)
    {
        if (sender is not Control fe) return;
        if (fe.DataContext is not Tmdb.Candidato elegida) return;
        if (fe.Tag is not PeliculaFila fila) return;

        _decididas.Recordar(fila.Paso.Origen, elegida);
        _decididas.Volcar();

        _veredictos[fila.Paso.Origen] = IdentificacionDePelicula.Decidir(
            fila.Paso.Ficha ?? new TituloDePelicula.Ficha("", null),
            _candidatas.TryGetValue(fila.Paso.Origen, out var cs) ? cs : Array.Empty<Tmdb.Candidato>(),
            elegida);

        Escribir(string.Format(Textos.Instancia.PeliculasLogElegida,
                               Path.GetFileName(fila.Paso.Origen),
                               TituloDePelicula.Canonico(new TituloDePelicula.Ficha(elegida.Titulo, elegida.Anio))));
        RecalcularPeliculas();
    }

    /// <summary>Deshacer lo elegido: vuelve a mandar la cascada.</summary>
    private void OnOlvidarPelicula(object sender, RoutedEventArgs e)
    {
        if (sender is not Control fe || fe.Tag is not PeliculaFila fila) return;

        _decididas.Olvidar(fila.Paso.Origen);
        _decididas.Volcar();

        var candidatos = _candidatas.TryGetValue(fila.Paso.Origen, out var cs)
            ? cs : Array.Empty<Tmdb.Candidato>();
        _veredictos[fila.Paso.Origen] = IdentificacionDePelicula.Decidir(
            fila.Paso.Ficha ?? new TituloDePelicula.Ficha("", null), candidatos);

        RecalcularPeliculas();
    }

    /// <summary>
    /// La casilla del encabezado marca o desmarca todo lo <b>aplicable</b>. Lo que no
    /// lo es no se toca: marcarlo no lo haría entrar, y dejarlo marcado insinuaría
    /// que sí.
    /// </summary>
    private void OnMarcarTodasPelis(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox c) return;
        foreach (var fila in _pelis.Where(x => x.ListoParaAplicar))
            fila.Marcado = c.IsChecked == true;
        PintarAplicarPeliculas();
    }

    /// <summary>
    /// Lo que va a costar: cruzar de disco, entrar en una nube donde no estaba, y los
    /// ficheros que solo están en la nube. Se reaprovecha el cálculo del reordenado de
    /// temporadas traduciendo los pasos, porque el riesgo de mover un fichero no
    /// depende de por qué se mueve. Solo cuenta lo MARCADO: avisar de un riesgo que
    /// has desmarcado es ruido.
    /// </summary>
    private void PintarRiesgoPeliculas()
    {
        var comoReordenado = _pelis
            .Where(x => x.Entra)
            .Select(x => new PlanDeReordenado.Paso(x.Paso.Origen, x.Paso.Destino, PlanDeReordenado.Porque.Va));

        var avisos = RiesgoDelReordenado.Mirar(comoReordenado, NubesDelEquipo.Registradas());

        if (avisos.Count == 0)
        {
            cajaRiesgoPelis.IsVisible = false;
            return;
        }

        lblRiesgoPelis.Text = string.Join("\n", avisos.Select(a => a.Que switch
        {
            RiesgoDelReordenado.Riesgo.CruzaVolumen =>
                string.Format(Textos.Instancia.ReordenarRiesgoVolumen, a.Cuantos),
            RiesgoDelReordenado.Riesgo.Nube =>
                string.Format(Textos.Instancia.ReordenarRiesgoNube, a.Cuantos, a.Detalle),
            _ => string.Format(Textos.Instancia.ReordenarRiesgoMarcador, a.Cuantos),
        }));
        cajaRiesgoPelis.IsVisible = true;
    }

    private void AplicarPeliculas()
    {
        var pares = _pelis.Where(x => x.Entra).Select(x => (x.Paso.Origen, x.Paso.Destino!)).ToList();
        if (pares.Count == 0) return;

        _hechoPelis = Mudanza.Aplicar(pares);

        lblBandaPelis.Text = _hechoPelis.Fallidos.Count == 0
            ? string.Format(Textos.Instancia.PeliculasHecho, _hechoPelis.Movidos.Count)
            : string.Format(Textos.Instancia.PeliculasHechoConFallos,
                            _hechoPelis.Movidos.Count, _hechoPelis.Fallidos.Count);

        // Un compañero que se queda atrás -un subtítulo cuyo destino estaba ocupado-
        // no se calla: para el servidor es como si no existiera.
        if (_hechoPelis.CompanerosSinMover.Count > 0)
            lblBandaPelis.Text += " " + string.Format(Textos.Instancia.CompanerosSinMover,
                                                     _hechoPelis.CompanerosSinMover.Count);

        bandaPelis.IsVisible = true;
        btnDeshacerPelis.IsVisible = _hechoPelis.Movidos.Count > 0;
        Escribir(lblBandaPelis.Text);

        // Se marca a mano en vez de recalcular: las rutas del plan son las de ANTES, y
        // volver a montarlo diría otra vez «se mueve» sobre ficheros que ya no están
        // ahí. Lo que se sabe de verdad es lo que devolvió la mudanza.
        // La decisión sigue al fichero: si se quedara en la ruta vieja se perderia justo
        // al aplicar lo que el usuario acaba de decidir.
        foreach (var m in _hechoPelis.Movidos) _decididas.Renombrado(m.Origen, m.Destino);
        _decididas.Volcar();

        var movidos = _hechoPelis.Movidos.Select(m => m.Origen).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _pelis.Count; i++)
            if (movidos.Contains(_pelis[i].Paso.Origen))
                _pelis[i] = new PeliculaFila
                {
                    Paso = _pelis[i].Paso with { Motivo = PlanDePeliculas.Porque.YaEsta, Destino = null },
                    Raiz = _pelis[i].Raiz,
                    Veredicto = _pelis[i].Veredicto,
                };

        PintarPeliculas();
    }

    private void DeshacerPeliculas()
    {
        if (_hechoPelis is null) return;

        int eran = _hechoPelis.Movidos.Count;
        int vueltos = Mudanza.Deshacer(_hechoPelis);
        bool aMedias = vueltos < eran;

        lblBandaPelis.Text = aMedias
            ? string.Format(Textos.Instancia.DeshacerAMedias, vueltos, eran - vueltos)
            : string.Format(Textos.Instancia.PeliculasDeshecho, vueltos);
        Escribir(lblBandaPelis.Text);

        // Si alguno NO pudo volver -lo normal es que esté abierto en el reproductor-,
        // el registro se conserva y el botón se queda: es el único sitio donde vive la
        // lista de qué fue a dónde, y tirarlo dejaba ese fichero desplazado para
        // siempre. Reintentar es seguro: lo que ya volvió se salta solo.
        btnDeshacerPelis.IsVisible = aMedias;
        if (!aMedias) _hechoPelis = null;

        RecalcularPeliculas();
    }

    /// <summary>
    /// El botón de identificar se puede pulsar cuando hay con qué preguntar. Cuando
    /// no, se queda visible y apagado <b>con el motivo al lado</b>: esconderlo dejaría
    /// la función invisible, y apagarlo sin explicación se lee como algo roto.
    /// </summary>
    private void PintarIdentificar()
    {
        bool listo = SettingsStore.Load().Tmdb.Listo;
        btnIdentificar.IsEnabled = listo && _hechoPelis is null;
        lblTmdbApagado.IsVisible = !listo;
    }

    /// <summary>
    /// Pregunta a TMDb por cada película y vuelve a montar el plan con lo que se haya
    /// identificado <b>con seguridad</b>. Lo dudoso se queda en la columna «Por qué».
    ///
    /// <para>
    /// Es un paso aparte y a petición, no algo que pase al analizar: una app de disco
    /// que sale a internet sola no es lo que nadie instaló. Lo ya preguntado sale de
    /// la caché, así que repetirlo no cuesta ni una consulta.
    /// </para>
    /// </summary>
    private async Task IdentificarPeliculas()
    {
        var ajustes = SettingsStore.Load().Tmdb;
        var clave = ajustes.ClaveElegida().Clave;
        if (!ajustes.Activo || string.IsNullOrEmpty(clave)) return;

        btnIdentificar.IsEnabled = false;

        // El idioma de la app es el idioma en el que se pide el título, porque es el
        // que se va a escribir en el disco.
        var idioma = Idioma.Elegir("en-US", "es-ES");
        var cache = CacheDePeliculas.Abrir(CacheDePeliculas.Predeterminada());

        // Solo lo que trae ficha: un extra no la lleva, y por él no se pregunta.
        var aPreguntar = _planPelis
            .Where(p => p.Ficha is { } fi && !string.IsNullOrWhiteSpace(fi.Titulo))
            .ToList();

        int hechas = 0, seguras = 0, dudas = 0;
        bool falloRed = false;

        foreach (var paso in aPreguntar)
        {
            var ficha = paso.Ficha!;
            lblPiePelis.Text = string.Format(Textos.Instancia.PeliculasIdentificando,
                                             hechas + 1, aPreguntar.Count);

            var candidatos = cache.Buscar(ficha.Titulo, ficha.Anio, idioma);
            if (candidatos is null)
            {
                var traidos = await Tmdb.Preguntar(ficha.Titulo, ficha.Anio, idioma, clave);

                // Un «no se pudo preguntar» NO se guarda: si se guardara, un rato sin
                // conexión dejaría esta película marcada como imposible para siempre.
                if (traidos is null) { falloRed = true; hechas++; continue; }

                cache.Guardar(ficha.Titulo, ficha.Anio, idioma, traidos);
                candidatos = traidos;
            }

            _candidatas[paso.Origen] = candidatos;

            var v = IdentificacionDePelicula.Decidir(ficha, candidatos, _decididas.Para(paso.Origen));
            _veredictos[paso.Origen] = v;
            if (v.SePuedeAplicar) seguras++; else dudas++;
            hechas++;
        }

        cache.Volcar();
        RecalcularPeliculas();

        lblPiePelis.Text = seguras == 0 && dudas == 0
            ? Textos.Instancia.PeliculasIdentificadaNinguna
            : dudas == 0
                ? string.Format(Textos.Instancia.PeliculasIdentificadasTodas, seguras)
                : string.Format(Textos.Instancia.PeliculasIdentificadas, seguras, dudas);

        if (falloRed) lblPiePelis.Text += " " + Textos.Instancia.PeliculasSinRed;
        Escribir(lblPiePelis.Text);
    }
}
