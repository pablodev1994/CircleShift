#!/usr/bin/env python3
"""Outside-in smoke check of the public CircleShift demo.

Talks to the demo the way a browser does: through the TLS edge and the web
container's /api/ and /hubs/ proxy. It signs in as one demo member, opens the
SignalR hub over WebSockets and over long polling, and signs out again. It
creates no posts, exchanges or messages, so it can run every few minutes.

    DEMO_SMOKE_PASSWORD=... python3 scripts/demo_smoke.py https://demo.example.org \\
        [--email laura@demo.circleshift.example] [--expect-version 1.0.0-rc.1] \\
        [--check-redirect] [--ca-file edge.crt]

Plain http is accepted only for loopback hosts (local rehearsals). The
password, cookies and tokens are never printed.

Exit codes: 0 every check passed, 1 a check failed, 2 usage error or the demo
could not be reached at all.
"""

from __future__ import annotations

import argparse
import base64
import http.client
import ipaddress
import json
import os
import socket
import ssl
import struct
import sys
import time
import urllib.parse
from collections.abc import Callable
from dataclasses import dataclass, field

DEFAULT_EMAIL = "laura@demo.circleshift.example"
HUB_PATH = "/hubs/conversations"
RECORD_SEPARATOR = "\x1e"
TIMEOUT_SECONDS = 15


class UsageError(Exception):
    """Bad arguments: exit 2."""


class Unreachable(Exception):
    """The demo did not answer at all: exit 2."""


@dataclass
class Response:
    status: int
    headers: list[tuple[str, str]]
    body: bytes

    def header_values(self, name: str) -> list[str]:
        return [value for key, value in self.headers if key.lower() == name.lower()]

    def header(self, name: str) -> str | None:
        values = self.header_values(name)
        return values[0] if values else None

    def text(self) -> str:
        return self.body.decode("utf-8", errors="replace")

    def json(self) -> object:
        return json.loads(self.body.decode("utf-8"))


@dataclass
class Cookie:
    value: str
    secure: bool
    http_only: bool


def parse_set_cookie(header: str) -> tuple[str, Cookie] | None:
    parts = [part.strip() for part in header.split(";")]
    if not parts or "=" not in parts[0]:
        return None
    name, value = parts[0].split("=", 1)
    attributes = {part.split("=", 1)[0].lower() for part in parts[1:]}
    return name.strip(), Cookie(value.strip(), "secure" in attributes, "httponly" in attributes)


def is_loopback(host: str) -> bool:
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


@dataclass
class Target:
    scheme: str
    host: str
    port: int
    ssl_context: ssl.SSLContext | None

    @property
    def https(self) -> bool:
        return self.scheme == "https"

    @property
    def host_header(self) -> str:
        default = 443 if self.https else 80
        return self.host if self.port == default else f"{self.host}:{self.port}"


def parse_target(url: str, ca_file: str | None) -> Target:
    parsed = urllib.parse.urlsplit(url)
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise UsageError("the demo URL must be http(s)://host[:port]")
    if parsed.path not in ("", "/") or parsed.query or parsed.fragment or parsed.username:
        raise UsageError("give only the demo origin, without a path, query or credentials")
    if parsed.scheme == "http" and not is_loopback(parsed.hostname):
        raise UsageError("plain http is only allowed for loopback hosts; the public demo is https")
    context = None
    if parsed.scheme == "https":
        context = ssl.create_default_context(cafile=ca_file)
    port = parsed.port or (443 if parsed.scheme == "https" else 80)
    return Target(parsed.scheme, parsed.hostname, port, context)


@dataclass
class Session:
    target: Target
    cookies: dict[str, Cookie] = field(default_factory=dict)

    def cookie_header(self) -> str:
        return "; ".join(f"{name}={cookie.value}" for name, cookie in self.cookies.items())

    def keep(self, response: Response) -> list[tuple[str, Cookie]]:
        received = []
        for header in response.header_values("Set-Cookie"):
            parsed = parse_set_cookie(header)
            if parsed is None:
                continue
            name, cookie = parsed
            received.append(parsed)
            if cookie.value:
                self.cookies[name] = cookie
            else:
                self.cookies.pop(name, None)
        return received

    def request(
        self,
        method: str,
        path: str,
        *,
        body: object | None = None,
        csrf: bool = False,
        with_cookies: bool = True,
        extra_headers: dict[str, str] | None = None,
    ) -> Response:
        headers = {"Host": self.target.host_header, "Accept": "application/json, text/html;q=0.9"}
        data = None
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if with_cookies and self.cookies:
            headers["Cookie"] = self.cookie_header()
        if csrf and "XSRF-TOKEN" in self.cookies:
            headers["X-XSRF-TOKEN"] = self.cookies["XSRF-TOKEN"].value
        if extra_headers:
            headers.update(extra_headers)
        response = raw_request(self.target, method, path, headers, data)
        if with_cookies:
            self.keep(response)
        return response


def raw_request(target: Target, method: str, path: str, headers: dict[str, str], data: bytes | None = None) -> Response:
    if target.https:
        connection: http.client.HTTPConnection = http.client.HTTPSConnection(
            target.host, target.port, timeout=TIMEOUT_SECONDS, context=target.ssl_context
        )
    else:
        connection = http.client.HTTPConnection(target.host, target.port, timeout=TIMEOUT_SECONDS)
    try:
        connection.request(method, path, body=data, headers=headers)
        response = connection.getresponse()
        return Response(response.status, response.getheaders(), response.read())
    finally:
        connection.close()


# ---- WebSocket (RFC 6455) client: just enough for the SignalR handshake ----


def websocket_frame(text: str) -> bytes:
    payload = text.encode("utf-8")
    mask = os.urandom(4)
    header = bytes([0x81])  # FIN + text frame
    length = len(payload)
    if length < 126:
        header += bytes([0x80 | length])
    elif length < 65536:
        header += bytes([0x80 | 126]) + struct.pack(">H", length)
    else:
        header += bytes([0x80 | 127]) + struct.pack(">Q", length)
    masked = bytes(byte ^ mask[index % 4] for index, byte in enumerate(payload))
    return header + mask + masked


def read_exact(stream: socket.socket, count: int) -> bytes:
    data = b""
    while len(data) < count:
        chunk = stream.recv(count - len(data))
        if not chunk:
            raise ConnectionError("connection closed")
        data += chunk
    return data


def read_websocket_text(stream: socket.socket) -> str:
    """Reads frames until a text frame arrives; returns its payload."""
    while True:
        first, second = read_exact(stream, 2)
        opcode = first & 0x0F
        length = second & 0x7F
        if length == 126:
            length = struct.unpack(">H", read_exact(stream, 2))[0]
        elif length == 127:
            length = struct.unpack(">Q", read_exact(stream, 8))[0]
        if second & 0x80:
            read_exact(stream, 4)  # servers never mask, but tolerate it
        payload = read_exact(stream, length)
        if opcode == 0x8:
            raise ConnectionError("server closed the WebSocket")
        if opcode == 0x1:
            return payload.decode("utf-8")


def open_websocket(target: Target, path: str, cookie_header: str) -> tuple[socket.socket, int, bytes]:
    """Sends the upgrade request; returns the socket, status code and any bytes after the headers."""
    stream: socket.socket = socket.create_connection((target.host, target.port), timeout=TIMEOUT_SECONDS)
    if target.https:
        assert target.ssl_context is not None
        stream = target.ssl_context.wrap_socket(stream, server_hostname=target.host)
    key = base64.b64encode(os.urandom(16)).decode("ascii")
    request = (
        f"GET {path} HTTP/1.1\r\n"
        f"Host: {target.host_header}\r\n"
        "Upgrade: websocket\r\n"
        "Connection: Upgrade\r\n"
        f"Sec-WebSocket-Key: {key}\r\n"
        "Sec-WebSocket-Version: 13\r\n"
        f"Origin: {target.scheme}://{target.host_header}\r\n"
        f"Cookie: {cookie_header}\r\n\r\n"
    )
    stream.sendall(request.encode("ascii"))
    raw = b""
    while b"\r\n\r\n" not in raw:
        chunk = stream.recv(4096)
        if not chunk:
            break
        raw += chunk
    head, _, rest = raw.partition(b"\r\n\r\n")
    status_line = head.split(b"\r\n", 1)[0].decode("ascii", errors="replace")
    try:
        status = int(status_line.split(" ")[1])
    except (IndexError, ValueError):
        status = 0
    return stream, status, rest


# ---- checks ----


@dataclass
class Result:
    name: str
    passed: bool
    detail: str


class Smoke:
    def __init__(
        self,
        target: Target,
        email: str,
        password: str,
        expect_version: str | None,
        check_redirect: bool,
    ) -> None:
        self.target = target
        self.email = email
        self.password = password
        self.expect_version = expect_version
        self.check_redirect = check_redirect
        self.session = Session(target)
        self.results: list[Result] = []
        self.signed_in = False

    def record(self, name: str, passed: bool, detail: str) -> bool:
        self.results.append(Result(name, passed, detail))
        return passed

    def run(self) -> list[Result]:
        try:
            first = self.session.request("GET", "/healthz", with_cookies=False)
        except (OSError, http.client.HTTPException) as error:
            raise Unreachable(type(error).__name__) from error
        self.check_healthz(first)
        steps: list[Callable[[], object]] = [
            self.check_live_version,
            self.check_private_health,
            self.check_app_headers,
        ]
        if self.check_redirect:
            steps.append(self.check_https_redirect)
        steps += [
            self.check_csrf_cookie,
            self.check_sign_in,
            self.check_hub_refuses_anonymous,
            self.check_hub_websocket,
            self.check_hub_long_polling,
            self.check_sign_out,
        ]
        for step in steps:
            try:
                step()
            except (OSError, http.client.HTTPException, ValueError, ConnectionError) as error:
                self.record(step.__name__.removeprefix("check_"), False, f"error: {type(error).__name__}")
        return self.results

    def check_healthz(self, response: Response) -> None:
        self.record(
            "healthz",
            response.status == 200 and response.text().strip() == "ok",
            f"status {response.status}",
        )

    def check_live_version(self) -> None:
        response = self.session.request("GET", "/health/live", with_cookies=False)
        if response.status != 200:
            self.record("live_version", False, f"status {response.status}")
            return
        body = response.json()
        version = body.get("version") if isinstance(body, dict) else None
        healthy = isinstance(body, dict) and body.get("status") == "Healthy"
        if self.expect_version is not None and version != self.expect_version:
            self.record("live_version", False, f"version {version!r}, expected {self.expect_version!r}")
            return
        self.record("live_version", healthy and isinstance(version, str), f"version {version}")

    def check_private_health(self) -> None:
        response = self.session.request("GET", "/health/ready", with_cookies=False)
        self.record("private_health", response.status == 404, f"/health/ready status {response.status}")

    def check_app_headers(self) -> None:
        response = self.session.request("GET", "/", with_cookies=False)
        problems = []
        if response.status != 200 or "<cs-root" not in response.text():
            problems.append(f"status {response.status} without the app shell")
        if response.header_values("X-Content-Type-Options") != ["nosniff"]:
            problems.append("nosniff missing or repeated")
        if response.header_values("X-Frame-Options") != ["DENY"]:
            problems.append("X-Frame-Options not DENY once")
        hsts = response.header_values("Strict-Transport-Security")
        if self.target.https and (len(hsts) != 1 or "max-age=" not in hsts[0]):
            problems.append("HSTS missing or repeated")
        if response.header("Server") not in (None, "nginx"):
            problems.append("server version disclosed")
        self.record("app_headers", not problems, "; ".join(problems) or "shell + security headers")

    def check_https_redirect(self) -> None:
        plain = Target("http", self.target.host, 80, None)
        response = raw_request(plain, "GET", "/healthz", {"Host": self.target.host})
        location = response.header("Location") or ""
        self.record(
            "https_redirect",
            response.status in (301, 308) and location.startswith(f"https://{self.target.host}"),
            f"status {response.status}",
        )

    def check_csrf_cookie(self) -> None:
        response = self.session.request("GET", "/api/v1/auth/csrf")
        token = self.session.cookies.get("XSRF-TOKEN")
        problems = []
        if response.status != 204:
            problems.append(f"status {response.status}")
        if token is None:
            problems.append("no XSRF-TOKEN cookie")
        elif self.target.https and not all(cookie.secure for cookie in self.session.cookies.values()):
            problems.append("cookie without Secure")
        self.record("csrf_cookie", not problems, "; ".join(problems) or "XSRF-TOKEN issued")

    def check_sign_in(self) -> None:
        before = set(self.session.cookies)
        response = self.session.request(
            "POST",
            "/api/v1/auth/sign-in",
            body={"email": self.email, "password": self.password},
            csrf=True,
        )
        new = [name for name in self.session.cookies if name not in before]
        session_cookies = [self.session.cookies[name] for name in new if "XSRF" not in name.upper()]
        problems = []
        if response.status != 200:
            problems.append(f"status {response.status}")
        if not session_cookies:
            problems.append("no session cookie")
        elif not all(cookie.http_only for cookie in session_cookies):
            problems.append("session cookie readable by scripts")
        elif self.target.https and not all(cookie.secure for cookie in session_cookies):
            problems.append("session cookie without Secure")
        self.signed_in = not problems
        self.record("sign_in", self.signed_in, "; ".join(problems) or "demo member signed in")

    def negotiate(self, with_cookies: bool) -> Response:
        return self.session.request("POST", f"{HUB_PATH}/negotiate?negotiateVersion=1", with_cookies=with_cookies)

    def check_hub_refuses_anonymous(self) -> None:
        response = self.negotiate(with_cookies=False)
        self.record("hub_refuses_anonymous", response.status == 401, f"negotiate status {response.status}")

    def connection_token(self) -> tuple[str | None, list[str]]:
        response = self.negotiate(with_cookies=True)
        if response.status != 200:
            return None, []
        body = response.json()
        if not isinstance(body, dict):
            return None, []
        transports = [str(entry.get("transport")) for entry in body.get("availableTransports", []) if isinstance(entry, dict)]
        token = body.get("connectionToken")
        return (token if isinstance(token, str) else None), transports

    def check_hub_websocket(self) -> None:
        if not self.signed_in:
            self.record("hub_websocket", False, "skipped: not signed in")
            return
        token, transports = self.connection_token()
        if token is None or "WebSockets" not in transports:
            self.record("hub_websocket", False, f"negotiate offered {transports or 'nothing'}")
            return
        path = f"{HUB_PATH}?id={urllib.parse.quote(token)}"
        stream, status, _ = open_websocket(self.target, path, self.session.cookie_header())
        try:
            if status != 101:
                self.record("hub_websocket", False, f"upgrade status {status}")
                return
            stream.sendall(websocket_frame('{"protocol":"json","version":1}' + RECORD_SEPARATOR))
            reply = read_websocket_text(stream)
            first = reply.split(RECORD_SEPARATOR, 1)[0]
            handshake = json.loads(first) if first else None
            ok = isinstance(handshake, dict) and "error" not in handshake
            self.record("hub_websocket", ok, "upgrade 101 + handshake" if ok else "handshake refused")
        finally:
            stream.close()

    def check_hub_long_polling(self) -> None:
        if not self.signed_in:
            self.record("hub_long_polling", False, "skipped: not signed in")
            return
        token, transports = self.connection_token()
        if token is None or "LongPolling" not in transports:
            self.record("hub_long_polling", False, f"negotiate offered {transports or 'nothing'}")
            return
        path = f"{HUB_PATH}?id={urllib.parse.quote(token)}"
        handshake = ('{"protocol":"json","version":1}' + RECORD_SEPARATOR).encode("utf-8")
        headers = {
            "Host": self.target.host_header,
            "Cookie": self.session.cookie_header(),
            "Content-Type": "text/plain;charset=UTF-8",
        }
        sent = raw_request(self.target, "POST", path, headers, handshake)
        if sent.status != 200:
            self.record("hub_long_polling", False, f"handshake send status {sent.status}")
            return
        # The server may answer a poll with an empty body before the handshake
        # reply is ready (each empty answer means "poll again").
        polled, first = None, ""
        for _ in range(3):
            polled = raw_request(self.target, "GET", f"{path}&_={int(time.time() * 1000)}", headers)
            first = polled.text().split(RECORD_SEPARATOR, 1)[0]
            if polled.status != 200 or first:
                break
        raw_request(self.target, "DELETE", path, headers)
        ok = polled is not None and polled.status == 200 and first.startswith("{") and "error" not in first
        detail = "handshake over long polling" if ok else f"poll status {polled.status if polled else 0}"
        self.record("hub_long_polling", ok, detail)

    def check_sign_out(self) -> None:
        if not self.signed_in:
            self.record("sign_out", False, "skipped: not signed in")
            return
        response = self.session.request("POST", "/api/v1/auth/sign-out", csrf=True)
        me = self.session.request("GET", "/api/v1/auth/me")
        self.record(
            "sign_out",
            response.status == 204 and me.status == 401,
            f"sign-out {response.status}, then /me {me.status}",
        )


def parse_args(argv: list[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Smoke-check the public CircleShift demo from outside.")
    parser.add_argument("url", help="demo origin, e.g. https://demo.example.org")
    parser.add_argument("--email", default=DEFAULT_EMAIL, help=f"demo member to sign in as (default {DEFAULT_EMAIL})")
    parser.add_argument("--expect-version", help="fail unless /health/live reports this version")
    parser.add_argument("--check-redirect", action="store_true", help="also check that http:// redirects to https://")
    parser.add_argument("--ca-file", help="extra CA bundle (self-signed rehearsal edges)")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None, environ: dict[str, str] | None = None) -> int:
    environ = dict(os.environ) if environ is None else environ
    try:
        args = parse_args(sys.argv[1:] if argv is None else argv)
    except SystemExit as exit_:
        return 0 if exit_.code == 0 else 2
    password = environ.get("DEMO_SMOKE_PASSWORD", "")
    try:
        if not password:
            raise UsageError("set DEMO_SMOKE_PASSWORD to the published demo password")
        target = parse_target(args.url, args.ca_file)
        if args.check_redirect and not target.https:
            raise UsageError("--check-redirect needs an https URL")
        smoke = Smoke(target, args.email, password, args.expect_version, args.check_redirect)
        results = smoke.run()
    except UsageError as error:
        print(f"usage error: {error}", file=sys.stderr)
        return 2
    except (Unreachable, ssl.SSLError) as error:
        print(f"demo unreachable: {type(error).__name__} {error}", file=sys.stderr)
        return 2
    for result in results:
        print(f"{'PASS' if result.passed else 'FAIL'} {result.name}: {result.detail}")
    passed = sum(result.passed for result in results)
    print(f"{passed}/{len(results)} checks passed")
    return 0 if passed == len(results) else 1


if __name__ == "__main__":
    sys.exit(main())
