"""Pruebas del complemento de YouTube.

Se corren con la biblioteca estandar -`python -m unittest`- a proposito: un
complemento de ejemplo que pide instalar pytest para leerlo es un complemento
que nadie lee.
"""
import os
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from youtube import (_suma_de, _vale, motor_js, _peticion_de_descarga, diagnostico_no_disponibles,
                     es_accesible, es_residuo, ficha_aprovechable,
                     historias_del_modelo, limpiar, segmentos, titulo_completo,
                     traer)


class LimpiarTitulo(unittest.TestCase):
    def test_quita_el_canal_y_la_coletilla(self):
        self.assertEqual(
            limpiar("Doraemon | El controlador del mar | Episodio 426 en español"),
            "El controlador del mar")

    def test_un_titulo_sin_barras_se_deja_en_paz(self):
        self.assertEqual(limpiar("El gorro de la suerte"), "El gorro de la suerte")


class SegmentosDelTitulo(unittest.TestCase):
    def test_devuelve_los_trozos_utiles_en_orden(self):
        self.assertEqual(
            segmentos("Doraemon | El controlador del mar | Alquiler estilo futurista | Episodio 426"),
            ["Doraemon", "El controlador del mar", "Alquiler estilo futurista"])


class DisponibilidadDeLaLista(unittest.TestCase):
    def test_un_error_parcial_de_yt_dlp_conserva_el_json_valido(self):
        salida = SimpleNamespace(returncode=1, stderr="video bloqueado",
                                 stdout='{"entries": [{"id": "bueno"}]}')

        self.assertEqual(ficha_aprovechable(salida)["entries"][0]["id"], "bueno")

    def test_una_respuesta_que_no_es_json_no_se_aprovecha(self):
        salida = SimpleNamespace(returncode=1, stderr="fallo", stdout="ruido")

        self.assertIsNone(ficha_aprovechable(salida))

    def test_un_hueco_sin_titulo_no_impide_procesar_los_accesibles(self):
        accesible = {"id": "bueno", "title": "Un episodio"}
        bloqueado = {"id": "cerrado", "title": None}

        self.assertTrue(es_accesible(accesible))
        self.assertFalse(es_accesible(bloqueado))
        self.assertIn("1 videos no disponibles",
                      diagnostico_no_disponibles([accesible, bloqueado]))
        self.assertIn("cerrado", diagnostico_no_disponibles([accesible, bloqueado]))

    def test_explica_la_causa_si_youtube_la_entrega(self):
        privado = {"id": "p", "title": "Private video", "availability": "private"}
        miembros = {"id": "m", "title": "Members only",
                    "availability": "subscriber_only"}

        self.assertFalse(es_accesible(privado))
        self.assertFalse(es_accesible(miembros))
        diagnostico = diagnostico_no_disponibles([privado, miembros])
        self.assertIn("1 privados", diagnostico)
        self.assertIn("1 solo para miembros", diagnostico)


class DescargarLosElegidos(unittest.TestCase):
    @staticmethod
    def proceso(*lineas, codigo=0):
        return SimpleNamespace(stdout=list(lineas), returncode=codigo,
                               wait=lambda: codigo)

    def test_rechaza_un_id_que_no_sea_de_youtube(self):
        with tempfile.TemporaryDirectory() as destino:
            ids, carpeta, reparo = _peticion_de_descarga(
                ["../../algo", "--destino", destino])

        self.assertIsNone(ids)
        self.assertIsNone(carpeta)
        self.assertIn("identificador", reparo)

    def test_descarga_solo_los_ids_recibidos_y_devuelve_el_fichero(self):
        with tempfile.TemporaryDirectory() as destino:
            fichero = os.path.join(destino, "Episodio [abcdefghijk].mp4")
            respuesta = self.proceso(
                "@@ONDINE_PROGRESS@@ 42.5%\n",
                "@@ONDINE_FILE@@" + fichero + "\n")
            with patch("youtube.shutil.which", return_value="yt-dlp"), \
                 patch("youtube.buscar_ytdlp", return_value="yt-dlp"), \
                 patch("youtube.version_ytdlp", return_value=""), \
                 patch("youtube.motor_js", return_value=[]), \
                 patch("youtube.subprocess.Popen", return_value=respuesta) as ejecutar, \
                 patch("youtube.decir") as decir:
                traer(["abcdefghijk", "--destino", destino])

        orden = ejecutar.call_args.args[0]
        self.assertEqual(orden[-1], "https://www.youtube.com/watch?v=abcdefghijk")
        self.assertTrue(any("best[height<=480]" in argumento for argumento in orden))
        hecho = [c.kwargs for c in decir.call_args_list if c.kwargs.get("tipo") == "hecho"]
        self.assertEqual(hecho[0]["ficheros"], [fichero])
        progresos = [c.kwargs for c in decir.call_args_list
                     if c.kwargs.get("tipo") == "progreso"]
        self.assertTrue(any(p.get("avance") == 0.425 for p in progresos))

    def test_un_bloqueado_no_impide_entregar_otro_que_si_bajo(self):
        with tempfile.TemporaryDirectory() as destino:
            fichero = os.path.join(destino, "Bueno [abcdefghijk].mp4")
            bien = self.proceso("@@ONDINE_FILE@@" + fichero + "\n")
            bloqueado = self.proceso("ERROR: Video unavailable\n", codigo=1)
            with patch("youtube.shutil.which", return_value="yt-dlp"), \
                 patch("youtube.buscar_ytdlp", return_value="yt-dlp"), \
                 patch("youtube.buscar_ytdlp", return_value="yt-dlp"), \
                 patch("youtube.version_ytdlp", return_value=""), \
                 patch("youtube.motor_js", return_value=[]), \
                 patch("youtube.subprocess.Popen", side_effect=[bien, bloqueado, bloqueado]), \
                 patch("youtube.decir") as decir:
                traer(["abcdefghijk", "lmnopqrstuv", "--destino", destino])

        hecho = [c.kwargs for c in decir.call_args_list if c.kwargs.get("tipo") == "hecho"]
        self.assertEqual(hecho[0]["ficheros"], [fichero])
        textos = [c.kwargs.get("texto", "") for c in decir.call_args_list]
        self.assertTrue(any("1 correctos" in texto and "1 no disponibles" in texto
                            for texto in textos))

    def test_un_403_reintenta_con_el_cliente_android_que_ofrece_el_video(self):
        with tempfile.TemporaryDirectory() as destino:
            fichero = os.path.join(destino, "Bueno [abcdefghijk].mp4")
            prohibido = self.proceso("video data: HTTP Error 403: Forbidden\n", codigo=1)
            bien = self.proceso("@@ONDINE_FILE@@" + fichero + "\n")
            with patch("youtube.shutil.which", return_value="yt-dlp"), \
                 patch("youtube.buscar_ytdlp", return_value="yt-dlp"), \
                 patch("youtube.version_ytdlp", return_value=""), \
                 patch("youtube.motor_js", return_value=[]), \
                 patch("youtube.subprocess.Popen", side_effect=[prohibido, bien]) as ejecutar, \
                 patch("youtube.decir"):
                traer(["abcdefghijk", "--destino", destino])

        self.assertEqual(ejecutar.call_count, 2)
        primera = ejecutar.call_args_list[0].args[0]
        segunda = ejecutar.call_args_list[1].args[0]
        self.assertNotEqual(primera, segunda)
        self.assertNotIn("--extractor-args", primera)
        self.assertIn("--extractor-args", segunda)
        self.assertIn("youtube:player_client=android", segunda)


class TituloConLaDescripcion(unittest.TestCase):
    """La descripcion manda SOLO cuando se demuestra que es el titulo y mas.

    El caso real: el video se titula con una historia y en realidad trae dos, y
    la segunda solo aparece en la descripcion. Sin esto Ondine da por bueno un
    fichero al que le falta la mitad.
    """

    def test_la_descripcion_aporta_el_segundo_segmento(self):
        self.assertEqual(
            titulo_completo(
                "Doraemon | El controlador del mar | Episodio 426 en español",
                "Doraemon | El controlador del mar | Alquiler estilo futurista | "
                "Episodio 426 en español - castellano\n\nOriginal Author: FUJIKO F FUJIO"),
            "El controlador del mar + Alquiler estilo futurista")

    def test_las_comillas_de_la_descripcion_no_estorban(self):
        self.assertEqual(
            titulo_completo(
                "Doraemon | Colonia para la memoria | Episodio 425 en español",
                'Doraemon | Colonia para la memoria | Robot "confesión" | Episodio 425'),
            'Colonia para la memoria + Robot "confesión"')

    def test_una_descripcion_que_no_habla_del_titulo_no_se_usa(self):
        """La red de seguridad, y la razon de que esto valga en cualquier canal.

        Cada canal escribe la descripcion a su manera: uno repite el titulo
        entero, otro pone «Suscribete». Por eso no se interpreta la descripcion
        -se comprueba que CONTIENE el titulo-. Donde no lo contiene, no se
        afirma nada y manda el titulo. Lo que falla es callarse, no inventarse
        una historia que no existe.
        """
        self.assertEqual(
            titulo_completo(
                "Doraemon | El controlador del mar | Episodio 426 en español",
                "Suscribete al canal y activa la campanita | Siguenos en redes"),
            "El controlador del mar")

    def test_una_descripcion_que_repite_el_titulo_no_añade_nada(self):
        self.assertEqual(
            titulo_completo(
                "Doraemon | El controlador del mar | Episodio 426 en español",
                "Doraemon | El controlador del mar | Episodio 426 en español"),
            "El controlador del mar")

    def test_el_marcador_NA_de_yt_dlp_no_es_una_historia(self):
        """«NA» es lo que imprime yt-dlp cuando el campo no existe.

        Tomarlo por texto convierte «no hay descripcion» en un titulo llamado
        NA, que se coteja contra el catalogo como cualquier otro.
        """
        self.assertEqual(
            titulo_completo("Doraemon | El controlador del mar | Episodio 426", "NA"),
            "El controlador del mar")

    def test_sin_descripcion_manda_el_titulo(self):
        for vacia in (None, "", "   "):
            self.assertEqual(
                titulo_completo("Doraemon | El controlador del mar | Episodio 426", vacia),
                "El controlador del mar")

    def test_solo_se_mira_la_primera_linea(self):
        """Las lineas de abajo son creditos y avisos legales, no titulos.

        «SHIN-EI Animation» colandose como segunda historia es peor que no
        mirar la descripcion: se compara contra el catalogo y no casa con nada.
        """
        self.assertEqual(
            titulo_completo(
                "Doraemon | El controlador del mar | Episodio 426",
                "Doraemon | El controlador del mar | Episodio 426\n"
                "Produced by SHIN-EI Animation | and TV Asahi"),
            "El controlador del mar")


if __name__ == "__main__":
    unittest.main()


class ElResiduoDelParser(unittest.TestCase):
    """Cuando la descripcion promete mas y la comprobacion no lo confirma.

    Es el unico sitio donde un modelo aporta algo: el parser ya resuelve lo que
    se puede comprobar, y lo que queda es justo lo que no se puede.
    """

    def test_sin_descripcion_no_hay_residuo(self):
        self.assertFalse(es_residuo("Doraemon | El gorro de la suerte", ""))

    def test_si_la_comprobacion_pasa_no_hay_residuo(self):
        # Aqui el parser YA lo resuelve solo: no hay nada que preguntar.
        self.assertFalse(es_residuo(
            "Doraemon | El gorro de la suerte | Episodio 12",
            "Doraemon | El gorro de la suerte | La maquina del tiempo | Episodio 12"))

    def test_si_la_descripcion_promete_mas_pero_no_contiene_al_titulo(self):
        # Tres trozos frente a los dos del titulo -«Doraemon» y el titulo, que
        # la coletilla ya se cae-, pero el titulo NO esta entre ellos: el parser
        # se calla -y hace bien-, y esto es lo que se le pregunta al modelo.
        self.assertTrue(es_residuo(
            "Doraemon | El gorro de la suerte | Episodio 12",
            "Doraemon | Un dia raro | Otro dia raro"))

    def test_una_descripcion_mas_corta_no_promete_nada(self):
        self.assertFalse(es_residuo(
            "Doraemon | El gorro de la suerte | Episodio 12",
            "Suscribete al canal"))


class LoQueDiceElModelo(unittest.TestCase):
    """Lo que conteste NO se cree a ciegas."""

    TITULO = "Doraemon | El gorro de la suerte | Episodio 12"

    def test_lo_normal(self):
        self.assertEqual(
            historias_del_modelo("El gorro de la suerte | La maquina del tiempo", self.TITULO),
            "El gorro de la suerte + La maquina del tiempo")

    def test_acepta_una_por_linea(self):
        self.assertEqual(
            historias_del_modelo("El gorro de la suerte\nLa maquina del tiempo", self.TITULO),
            "El gorro de la suerte + La maquina del tiempo")

    def test_si_dice_que_no_lo_sabe_no_se_usa(self):
        self.assertIsNone(historias_del_modelo("NO LO SE", self.TITULO))
        self.assertIsNone(historias_del_modelo("NO LO SÉ", self.TITULO))
        self.assertIsNone(historias_del_modelo("I DO NOT KNOW", self.TITULO))

    def test_una_respuesta_vacia_no_se_usa(self):
        self.assertIsNone(historias_del_modelo("", self.TITULO))
        self.assertIsNone(historias_del_modelo("   \n  ", self.TITULO))

    def test_si_no_incluye_el_titulo_que_ya_sabemos_no_se_usa(self):
        # Lo unico que se sabe seguro es el titulo del video. Una respuesta que
        # se lo salta esta hablando de otra cosa, y ahi el modelo se lo esta
        # inventando con el mismo aplomo con el que acierta.
        self.assertIsNone(historias_del_modelo(
            "Un dia raro | Otro dia raro", self.TITULO))

    def test_una_parrafada_no_se_usa(self):
        # Se pidio breve y literal. Si contesta explicando, no ha entendido la
        # pregunta y lo que traiga dentro no es una lista de titulos.
        largo = "El gorro de la suerte, " + "bla " * 200
        self.assertIsNone(historias_del_modelo(largo, self.TITULO))

    def test_demasiadas_historias_no_se_usan(self):
        # Un episodio de estos trae dos o tres. Seis es que ha listado la
        # temporada entera.
        seis = " | ".join(["El gorro de la suerte"] + [f"Historia {i}" for i in range(5)])
        self.assertIsNone(historias_del_modelo(seis, self.TITULO))

    def test_si_solo_dice_el_titulo_que_ya_sabemos_no_aporta(self):
        self.assertIsNone(historias_del_modelo("El gorro de la suerte", self.TITULO))


class MotorDeJavaScript(unittest.TestCase):
    """Sin motor de JavaScript YouTube solo da miniaturas: el fallo real era este."""

    def _con(self, presentes):
        # Hermetico: ni el deno propio ni los sitios habituales de ESTA maquina cuentan.
        class _Todo:
            def __enter__(s):
                s.ps = [patch("youtube.shutil.which",
                              side_effect=lambda n: "/usr/bin/" + n if n in presentes else None),
                        patch("youtube._deno_propio", return_value=None),
                        patch("youtube._en_sitios_habituales", return_value=None),
                        patch("youtube._vale", return_value=True)]
                for p in s.ps: p.start()
            def __exit__(s, *a):
                for p in s.ps: p.stop()
        return _Todo()

    def test_con_deno_no_hace_falta_decir_nada(self):
        with self._con({"deno", "node"}):
            self.assertEqual(motor_js(), [])

    def test_sin_deno_pero_con_node_se_le_dice_cual_usar(self):
        with self._con({"node"}):
            self.assertEqual(motor_js(), ["--js-runtimes", "node:/usr/bin/node"])

    def test_sin_ninguno_devuelve_none(self):
        with self._con(set()):
            self.assertIsNone(motor_js())

    def test_el_error_sin_motor_lo_explica(self):
        fallo = SimpleNamespace(stdout=iter(["ERROR: Requested format is not available\n"]),
                                returncode=1)
        with tempfile.TemporaryDirectory() as destino, \
             patch("youtube.asegurar_motor_js", return_value=None), \
             patch("youtube.motor_js", return_value=None), \
             patch("youtube.version_ytdlp", return_value=""), \
             patch("youtube.buscar_ytdlp", return_value="yt-dlp"), \
             patch("youtube._descargar_un_video", return_value=([], ["ERROR: Requested format is not available"])), \
             patch("youtube.decir"), \
             patch("youtube.error", side_effect=SystemExit) as error:
            with self.assertRaises(SystemExit):
                traer(["abcdefghijk", "--destino", destino])
        self.assertIn("deno", error.call_args.args[0])


class CuandoFalla(unittest.TestCase):
    """El caso real: un yt-dlp de hace dos meses decia «bloqueado» y no lo estaba."""

    def _traer(self, respuestas, js, version="2026.12.12", instalado=None):
        with tempfile.TemporaryDirectory() as destino, \
             patch("youtube.version_ytdlp", return_value=version), \
             patch("youtube.motor_js", return_value=js), \
             patch("youtube.asegurar_motor_js", return_value=instalado) as instalar, \
             patch("youtube.buscar_ytdlp", return_value="/x/yt-dlp"), \
             patch("youtube._descargar_un_video", side_effect=respuestas) as bajar, \
             patch("youtube.decir"), \
             patch("youtube.error", side_effect=SystemExit) as error:
            try:
                traer(["abcdefghijk", "--destino", destino])
            except SystemExit:
                pass
        mensaje = error.call_args.args[0] if error.called else ""
        return mensaje, [c.args[0] for c in bajar.call_args_list], instalar.call_count

    def test_se_cuenta_el_primer_motivo_y_como_actualizar(self):
        mensaje, llamadas, _ = self._traer(
            [([], ["ERROR: blocked it"]), ([], ["ERROR: Requested format is not available"])], js=[])
        self.assertEqual(len(llamadas), 2)
        self.assertIn("blocked it", mensaje)
        self.assertNotIn("Requested format", mensaje)
        self.assertIn("/x/yt-dlp -U", mensaje)
        self.assertIn("2026.12.12", mensaje)

    def test_si_baja_a_la_primera_no_se_instala_nada(self):
        _, llamadas, instalaciones = self._traer([(["a.mp4"], [])], js=None)
        self.assertEqual((len(llamadas), instalaciones), (1, 0))

    def test_si_falla_sin_motor_se_instala_y_se_reintenta_con_el(self):
        _, llamadas, instalaciones = self._traer(
            [([], ["ERROR: x"]), (["a.mp4"], [])], js=None,
            instalado=["--js-runtimes", "deno:/d"])
        self.assertEqual(instalaciones, 1)
        self.assertIn("deno:/d", llamadas[1])

    def test_a_un_ytdlp_antiguo_no_se_le_pasa_js_runtimes(self):
        mensaje, llamadas, instalaciones = self._traer(
            [([], ["ERROR: x"]), ([], ["ERROR: y"])], js=["--js-runtimes", "deno:/d"],
            version="2025.06.30")
        self.assertNotIn("--js-runtimes", llamadas[0])
        self.assertEqual(instalaciones, 0)
        self.assertIn("2025.06.30", mensaje)


class InstalarDeno(unittest.TestCase):
    H = "ab" * 32

    def test_suma_en_los_dos_formatos(self):
        self.assertEqual(_suma_de(self.H + "  deno.zip\n"), self.H)
        windows = ("\r\nAlgorithm : SHA256\r\nHash      : " + self.H.upper()
                   + "\r\nPath      : C:\\a\\deno.zip\r\n")
        self.assertEqual(_suma_de(windows), self.H)
        self.assertIsNone(_suma_de("Not Found"))

    def test_un_motor_antiguo_no_cuenta(self):
        for salida, vale in (("v18.19.1", False), ("v22.0.0", True)):
            with patch("youtube.subprocess.run", return_value=SimpleNamespace(stdout=salida)):
                self.assertEqual(_vale("node", "node"), vale, salida)

    def test_deno_de_su_instalador_se_encuentra_fuera_del_path(self):
        with patch("youtube.shutil.which", return_value=None), \
             patch("youtube._deno_propio", return_value=None), \
             patch("youtube._vale", return_value=True), \
             patch("youtube._en_sitios_habituales",
                   side_effect=lambda n: "/casa/.deno/bin/deno" if n == "deno" else None):
            self.assertEqual(motor_js(), ["--js-runtimes", "deno:/casa/.deno/bin/deno"])
