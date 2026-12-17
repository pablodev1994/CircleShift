"""Tests for demo_smoke.py: python3 -m unittest discover -s scripts -p 'test_*.py'"""

import contextlib
import http.server
import io
import socket
import struct
import threading
import unittest

import demo_smoke

PASSWORD = "published-demo-password-1"


class FixedHandler(http.server.BaseHTTPRequestHandler):
    """Answers every request with 404, like a host that is up but not the demo."""

    def do_GET(self):  # noqa: N802 (http.server naming)
        self.send_response(404)
        self.send_header("Content-Length", "0")
        self.end_headers()

    do_POST = do_GET  # noqa: N815

    def log_message(self, *args):
        pass


def run_main(argv, password=PASSWORD):
    out, err = io.StringIO(), io.StringIO()
    environ = {"DEMO_SMOKE_PASSWORD": password} if password else {}
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        code = demo_smoke.main(argv, environ)
    return code, out.getvalue(), err.getvalue()


def free_port():
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


class TargetTest(unittest.TestCase):
    def test_public_hosts_need_https(self):
        with self.assertRaises(demo_smoke.UsageError):
            demo_smoke.parse_target("http://demo.example.org", None)

    def test_loopback_http_is_allowed_for_rehearsals(self):
        for url in ("http://127.0.0.1:8080", "http://localhost:8080", "http://[::1]:8080"):
            target = demo_smoke.parse_target(url, None)
            self.assertFalse(target.https)

    def test_https_default_port_is_left_out_of_the_host_header(self):
        target = demo_smoke.parse_target("https://demo.example.org", None)
        self.assertEqual((target.port, target.host_header), (443, "demo.example.org"))
        self.assertEqual(demo_smoke.parse_target("https://demo.example.org:8443", None).host_header, "demo.example.org:8443")

    def test_only_an_origin_is_accepted(self):
        for url in (
            "https://demo.example.org/app",
            "https://demo.example.org/?x=1",
            "https://user:pw@demo.example.org",
            "ftp://demo.example.org",
            "demo.example.org",
        ):
            with self.subTest(url=url), self.assertRaises(demo_smoke.UsageError):
                demo_smoke.parse_target(url, None)


class CookieTest(unittest.TestCase):
    def test_attributes_are_read_case_insensitively(self):
        name, cookie = demo_smoke.parse_set_cookie("__Host-cs=abc; path=/; SECURE; HttpOnly; samesite=lax")
        self.assertEqual((name, cookie.value, cookie.secure, cookie.http_only), ("__Host-cs", "abc", True, True))

    def test_plain_cookie(self):
        name, cookie = demo_smoke.parse_set_cookie("XSRF-TOKEN=t%3D1; path=/")
        self.assertEqual((name, cookie.value, cookie.secure, cookie.http_only), ("XSRF-TOKEN", "t%3D1", False, False))

    def test_malformed_header_is_ignored(self):
        self.assertIsNone(demo_smoke.parse_set_cookie("no-equals-sign"))

    def test_expired_cookie_is_dropped_from_the_jar(self):
        session = demo_smoke.Session(demo_smoke.parse_target("http://127.0.0.1:1", None))
        session.keep(demo_smoke.Response(200, [("Set-Cookie", "a=1; path=/")], b""))
        session.keep(demo_smoke.Response(200, [("Set-Cookie", "a=; expires=Thu, 01 Jan 1970 00:00:00 GMT")], b""))
        self.assertEqual(session.cookies, {})


class WebSocketFrameTest(unittest.TestCase):
    def unmask(self, frame):
        self.assertEqual(frame[0], 0x81)
        self.assertTrue(frame[1] & 0x80, "client frames must be masked")
        length = frame[1] & 0x7F
        offset = 2
        if length == 126:
            length = struct.unpack(">H", frame[2:4])[0]
            offset = 4
        mask = frame[offset : offset + 4]
        payload = frame[offset + 4 :]
        self.assertEqual(len(payload), length)
        return bytes(byte ^ mask[index % 4] for index, byte in enumerate(payload)).decode("utf-8")

    def test_short_and_extended_lengths_round_trip(self):
        for text in ('{"protocol":"json","version":1}\x1e', "x" * 300, "é" * 70):
            with self.subTest(length=len(text)):
                self.assertEqual(self.unmask(demo_smoke.websocket_frame(text)), text)

    def test_server_text_frame_is_read_after_control_frames(self):
        left, right = socket.socketpair()
        with left, right:
            right.sendall(bytes([0x89, 0x00]))  # ping, empty
            right.sendall(bytes([0x81, 0x03]) + b"{}\x1e")
            self.assertEqual(demo_smoke.read_websocket_text(left), "{}\x1e")

    def test_close_frame_is_an_error(self):
        left, right = socket.socketpair()
        with left, right:
            right.sendall(bytes([0x88, 0x00]))
            with self.assertRaises(ConnectionError):
                demo_smoke.read_websocket_text(left)


class MainTest(unittest.TestCase):
    def test_missing_password_is_a_usage_error(self):
        code, _, err = run_main(["https://demo.example.org"], password=None)
        self.assertEqual(code, 2)
        self.assertIn("DEMO_SMOKE_PASSWORD", err)

    def test_plain_http_public_host_is_refused_before_any_request(self):
        code, _, err = run_main(["http://demo.example.org"])
        self.assertEqual(code, 2)
        self.assertIn("https", err)

    def test_redirect_check_needs_https(self):
        code, _, _ = run_main(["http://127.0.0.1:1", "--check-redirect"])
        self.assertEqual(code, 2)

    def test_nothing_listening_is_unreachable(self):
        code, out, err = run_main([f"http://127.0.0.1:{free_port()}"])
        self.assertEqual(code, 2)
        self.assertEqual(out, "")
        self.assertIn("unreachable", err)

    def test_wrong_service_fails_every_check_without_printing_the_password(self):
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), FixedHandler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            code, out, err = run_main([f"http://127.0.0.1:{server.server_address[1]}"])
        finally:
            server.shutdown()
            server.server_close()
        self.assertEqual(code, 1)
        self.assertIn("FAIL healthz", out)
        self.assertIn("FAIL sign_in", out)
        self.assertIn("FAIL hub_websocket: skipped: not signed in", out)
        self.assertIn("1/10 checks passed", out)
        self.assertNotIn(PASSWORD, out + err)


if __name__ == "__main__":
    unittest.main()
