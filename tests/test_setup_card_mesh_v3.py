"""V3 mesh, abort recovery and precision preference. No installed NX required."""
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace as NS
from unittest import TestCase
from unittest.mock import Mock, patch
import base64
import math
import struct

from test_setup_card_model import nx_fixture
from test_setup_card_times import NEW as card


class Stop(Exception):
    ErrorCode = 66


def session_fixture(**kwargs):
    nx, part, camera, body, facet, session = nx_fixture(**kwargs)
    abort = NS(AskFlagStatus=Mock(return_value=False), ClearAbort=Mock())
    nx.UF.UFSession.GetUFSession = lambda: NS(Abort=abort, Facet=facet)
    return nx, part, camera, body, facet, session, abort


class MeshV3(TestCase):
    def test_lowest_slider_ticks_stay_in_the_nx_angular_range(self):
        for k in (.01, .02, .03, .04, .05, .25, .5, 1.):
            nx, part, camera, body, facet, session, abort = session_fixture()
            card.collect_project_model(nx, part, camera, k)
            params = facet.parameters[0][1]
            self.assertAlmostEqual(params.SurfaceDistTolerance, .01/k)
            self.assertEqual(params.SurfaceDistTolerance, params.CurveDistTolerance)
            self.assertAlmostEqual(params.SurfaceAngularTolerance, math.radians(min(75., 3./k)))
            self.assertEqual(params.SurfaceAngularTolerance, params.CurveAngularTolerance)

    def test_one_read_only_retry_on_previous_stop(self):
        abort = session_fixture()[-1]
        uf = NS(Abort=abort)
        nx = NS(UF=NS(UFSession=NS(GetUFSession=lambda: uf)))
        work = object()

        class Parts:
            @property
            def Work(self):
                return read()

            Display = work

        session = NS(Parts=Parts())
        read = Mock(side_effect=[Stop(), work])
        self.assertEqual(card.startup_parts(nx, session), (work, work))
        abort.ClearAbort.assert_called_once_with()
        for issue, attempts in [(Stop, 2), (RuntimeError, 1)]:
            read = Mock(side_effect=issue)
            with self.assertRaises(issue):
                card.startup_parts(nx, session)
            self.assertEqual(read.call_count, attempts)
        self.assertEqual(abort.ClearAbort.call_count, 2)

    def test_work_in_progress_does_not_fall_back_to_faces_or_hide_a_stop_in_normals(self):
        for method in ('FacetSolid', 'CycleFacets', 'AskVerticesOfFacet', 'AskNormalsOfFacet'):
            with self.subTest(method=method):
                nx, part, camera, body, facet, session, abort = session_fixture()
                order = []
                abort.ClearAbort.side_effect = lambda: order.append('clear')
                session.UndoToMark.side_effect = lambda *args: order.append('undo')
                session.DeleteUndoMark.side_effect = lambda *args: order.append('delete')
                with patch.object(facet, method, side_effect=Stop(), create=True):
                    with self.assertRaises(card.NxUserAbort):
                        card.collect_project_model(nx, part, camera)
                self.assertEqual(order, ['clear', 'undo', 'delete'])
                body.GetFaces.assert_not_called()
                self.assertEqual(card.collect_project_model(nx, part, camera)['triangles'], 1)

    def test_check_pending_stop_and_first_stop_in_undo(self):
        for during_undo in (False, True):
            nx, part, camera, body, facet, session, abort = session_fixture()
            if during_undo:
                session.UndoToMark.side_effect = [Stop(), None]
            else:
                abort.AskFlagStatus.side_effect = [False, True]
            with self.assertRaises(card.NxUserAbort):
                card.collect_project_model(nx, part, camera)
            abort.ClearAbort.assert_called_once_with()
            self.assertEqual(session.UndoToMark.call_count, 2 if during_undo else 1)
            session.DeleteUndoMark.assert_called_once_with(10, None)
            body.GetFaces.assert_not_called()

    def test_undo_failure_never_restarts_mesh_and_limit_precedes_buffer_access(self):
        nx, part, camera, body, facet, session, abort = session_fixture(count=3)
        with patch.object(card, 'triangle_reader', side_effect=AssertionError):
            with self.assertRaises(card.ProjectModelLimitError):
                card.collect_project_model(nx, part, camera, triangle_limit=2)
        session.UndoToMark.side_effect = RuntimeError('cannot undo')
        with self.assertRaisesRegex(card.ProjectFacetCleanupError, 'cannot undo'):
            card.collect_project_model(nx, part, camera)
        abort.ClearAbort.assert_not_called()
        body.GetFaces.assert_not_called()
        self.assertEqual(session.DeleteUndoMark.call_count, 1)

    def test_both_readers_preserve_triangle_winding_normals_and_projection(self):
        nx, part, camera, body, facet, session, abort = session_fixture(units='Inches', count=2)
        camera['axes'] = [(0, 1, 0), (-1, 0, 0), (0, 0, 1)]
        facet.AskNormalsOfFacet = lambda tag, ident: (3, ((0., 2., 0.),)*3)
        original = card.collect_project_model(nx, part, camera, .5)
        readers = (facet.AskVerticesOfFacet, facet.AskNormalsOfFacet)
        with patch.object(card, 'triangle_reader', return_value=readers) as choose:
            model = card.collect_project_model(nx, part, camera, .5)
            choose.assert_called_once()
        for key in ('vertices', 'normals', 'triangles', 'aspect', 'projection'):
            self.assertEqual(model[key], original[key])
        self.assertEqual(base64.b64decode(model['normals']), struct.pack('<hhh',32767,0,0)*6)
        self.assertEqual(base64.b64decode(model['vertices']),
                         struct.pack('<9f', -.5,.5,0, -.5,-.5,0, .5,.5,0)*2)
        self.assertAlmostEqual(facet.parameters[-1][1].SurfaceDistTolerance, .02/25.4)


class MeshPreference(TestCase):
    def test_x_keeps_only_the_last_accuracy_and_merges_existing_settings(self):
        nx, part, *_ = session_fixture()
        ui = NS(LockUgAccess=Mock(), UnlockUgAccess=Mock())
        nx.UF.UFSession.GetUFSession = lambda: NS(Ui=ui)
        nx.UF.UFConstants = NS(UF_UI_FROM_CUSTOM=1)
        nx.CAM = NS(CAMSetup=NS(View=NS(ProgramOrder=1)))
        part.CAMSetup = NS(GetRoot=lambda view: None)
        rows = [dict(key='A', path=('A',), name='A', ancestors=(), parent=None, operation_count=1)]

        def close(view, handle, native):
            view['options'] = dict(view['options'], number_operations=True, create_project_model=False,
                                   project_model_accuracy=.37, project_model_triangle_limit='450 000')

        with TemporaryDirectory() as folder:
            ini = Path(folder) / 'preferences.ini'
            memory = card.MenuMemory(Path(folder)/'part.prt', 'user', ini)
            original = dict(card.preparation_options(), create_project_model=True, project_model_accuracy=.33333)
            self.assertTrue(memory.save_options(original))
            with patch.object(card, 'cam_tree'), patch.object(card, 'setup_folder_inventory', return_value=rows), \
                    patch.object(card, 'panel_prompt', side_effect=close):
                with self.assertRaises(card.ExportCancelled):
                    card.ask_setup_folders(nx, part, memory)
            self.assertEqual(card.MenuMemory(Path(folder)/'part.prt', 'user', ini).read_options(),
                             dict(original, project_model_accuracy=.37))
            self.assertEqual(list(Path(folder).iterdir()), [ini])
            ui.UnlockUgAccess.assert_called_once_with(1)
