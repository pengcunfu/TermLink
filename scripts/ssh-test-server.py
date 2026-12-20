"""TermLink 本地 SSH 测试服务器（仅开发验证用，依赖 paramiko）。

用法：
    python scripts/ssh-test-server.py --port 2222 --user test --password test123

行为：
    - 密码认证；首次连接返回随机生成的主机密钥（每次启动指纹不同）
    - 打开 shell 后先输出欢迎语，之后把收到的每段输入原样回显（加 ECHO: 前缀）
    - 收到包含 exit-test 的输入后关闭会话
"""

import argparse
import socket
import sys
import threading

import paramiko


class TestServer(paramiko.ServerInterface):
    def __init__(self, username, password, shell_event):
        self.username = username
        self.password = password
        self.shell_event = shell_event

    def check_auth_password(self, username, password):
        if username == self.username and password == self.password:
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def get_allowed_auths(self, username):
        return "password"

    def check_channel_request(self, kind, chanid):
        if kind == "session":
            return paramiko.OPEN_SUCCEEDED
        return paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_pty_request(self, channel, term, width, height, pixelwidth, pixelheight, modes):
        return True

    def check_channel_shell_request(self, channel):
        self.shell_event.set()
        return True

    def check_channel_window_change_request(self, channel, width, height, pixelwidth, pixelheight):
        return True


def handle_client(client, host_key, args):
    transport = paramiko.Transport(client)
    transport.add_server_key(host_key)
    shell_event = threading.Event()
    server = TestServer(args.user, args.password, shell_event)
    try:
        transport.start_server(server=server)
        channel = transport.accept(20)
        if channel is None:
            return
        if not shell_event.wait(10):
            return
        channel.sendall(b"Welcome to TermLink test SSH\r\n")
        while True:
            data = channel.recv(4096)
            if not data:
                break
            if b"exit-test" in data:
                channel.sendall(b"bye\r\n")
                break
            channel.sendall(b"ECHO:" + data)
        channel.close()
    except Exception as exc:  # noqa: BLE001
        print(f"[ssh-test-server] client error: {exc}", file=sys.stderr)
    finally:
        try:
            transport.close()
        except Exception:  # noqa: BLE001
            pass


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=2222)
    parser.add_argument("--user", default="test")
    parser.add_argument("--password", default="test123")
    args = parser.parse_args()

    host_key = paramiko.RSAKey.generate(2048)
    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    sock.bind((args.host, args.port))
    sock.listen(16)
    print(f"[ssh-test-server] listening on {args.host}:{args.port} user={args.user}", flush=True)
    try:
        while True:
            client, _addr = sock.accept()
            threading.Thread(target=handle_client, args=(client, host_key, args), daemon=True).start()
    except KeyboardInterrupt:
        pass
    finally:
        sock.close()


if __name__ == "__main__":
    main()
