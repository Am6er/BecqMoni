import json
from pathlib import Path
import socket
import unittest

import rest_suite
from mocks import mock_mdns, mock_rest


class StandVerdictTests(unittest.TestCase):
    def test_only_a_completed_target_can_catch_a_mutation(self):
        failures = [
            (0, "PASS case"),
            (0, "checks executed: 0\nPASS case"),
            (124, "BAD timeout\nFAIL case: timeout"),
            (2, "FAIL case: the mock request log could not be read"),
            (1, "FAIL case: clock sync with the mock failed: timeout"),
            (1, "FAIL different-case: assertion"),
            (1, "previous output with no verdict"),
        ]
        for code, output in failures:
            with self.subTest(code=code, output=output):
                result = rest_suite.scenario_result("case", code, output)
                self.assertIsNone(result)
                self.assertEqual(rest_suite.mutation_label({"case": (result, output)}, "case"), "INCOMPLETE")

        for code, result, text, label in (
            (0, True, "checks executed: 1\nPASS case", "GREEN"),
            (0, True, "n/a: missing form\nchecks executed: 0\nPASS case", "INCOMPLETE"),
            (1, False, "checks executed: 1\nFAIL case: assertion", "RED"),
        ):
            with self.subTest(label=label):
                self.assertIs(rest_suite.scenario_result("case", code, text), result)
                self.assertEqual(rest_suite.mutation_label({"case": (result, text)}, "case"), label)


class RecordedCaseTests(unittest.TestCase):
    def test_recorded_spectra_and_deliberately_malformed_bodies(self):
        for path in (Path(__file__).parent / "fixtures" / "responses").glob("*.json"):
            with self.subTest(name=path.name):
                mock_rest.check_recorded_case(path.name, path.read_bytes())
        mock_rest.check_recorded_case("broken.json", b'{"bins": [1,')

    def test_contradictory_recorded_body_refused_before_overrides(self):
        body = json.dumps({"bins": [1, 2], "total": 2}).encode("utf-8")
        with self.assertRaisesRegex(ValueError, "bad.json: sum"):
            mock_rest.check_recorded_case("bad.json", body)


class MockPortTests(unittest.TestCase):
    def test_mdns_holds_all_endpoints_at_the_reported_port(self):
        udp, servers = mock_mdns.open_sockets(0)
        try:
            self.assertEqual(len(servers), len(mock_mdns.BOARD_SERVERS))
            port = udp.getsockname()[1]
            self.assertGreater(port, 0)
            targets = [("127.0.0.1", socket.SOCK_DGRAM)]
            for server, (ip, _) in zip(servers, mock_mdns.BOARD_SERVERS):
                self.assertEqual(server.socket.getsockname(), (ip, port))
                targets.append((ip, socket.SOCK_STREAM))
            for ip, kind in targets:
                with self.subTest(ip=ip), socket.socket(socket.AF_INET, kind) as competitor:
                    with self.assertRaises(OSError):
                        competitor.bind((ip, port))
        finally:
            udp.close()
            for server in servers:
                server.server_close()


class WorkerTests(unittest.TestCase):
    def test_no_unbounded_join_in_harness(self):
        for path in (Path(__file__).parent / "harness").glob("*.cs"):
            with self.subTest(name=path.name):
                self.assertNotRegex(path.read_text(encoding="utf-8-sig"), r"\.Join\(\s*\)")


if __name__ == "__main__":
    unittest.main()
