"""TermLink 本地 SSH 测试服务器（仅开发验证用，依赖 paramiko）。

用法：
    python scripts/ssh-test-server.py --port 2222 --user test --password test123

行为：
    - 密码认证；首次连接返回随机生成的主机密钥（每次启动指纹不同）
    - 打开 shell 后先输出欢迎语，之后把收到的每段输入原样回显（加 ECHO: 前缀）
    - 收到包含 exit-test 的输入后关闭会话
    - 支持 exec 通道（供 AI Agent 远程执行测试）：输出 `EXEC:<command>`，命令含 fail 时退出码 2，
      含 stderr 时额外输出 `EXEC-ERR` 到标准错误
    - 提供 SFTP 子系统，根目录映射到进程启动时创建的临时目录（退出时清理）
"""

import argparse
import os
import posixpath
import shutil
import socket
import stat
import sys
import tempfile
import threading

import paramiko


class TestSftpHandle(paramiko.SFTPHandle):
    def stat(self):
        try:
            return paramiko.SFTPAttributes.from_stat(os.fstat(self.readfile.fileno()))
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)

    def chattr(self, attr):
        if attr.st_mode is not None and self.filename:
            try:
                os.chmod(self.filename, stat.S_IMODE(attr.st_mode))
            except OSError as exc:
                return paramiko.SFTPServer.convert_errno(exc.errno)
        return paramiko.SFTP_OK


class TestSftpInterface(paramiko.SFTPServerInterface):
    ROOT = ""

    def _real(self, path):
        normalized = posixpath.normpath("/" + (path or "/").replace("\\", "/"))
        rel = normalized.lstrip("/")
        full = os.path.join(self.ROOT, *rel.split("/")) if rel else self.ROOT
        return full, normalized

    def _attrs(self, full, normalized):
        attr = paramiko.SFTPAttributes.from_stat(os.lstat(full))
        attr.filename = posixpath.basename(normalized)
        return attr

    def list_folder(self, path):
        full, normalized = self._real(path)
        try:
            names = os.listdir(full)
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)
        result = []
        for name in names:
            try:
                result.append(self._attrs(os.path.join(full, name), posixpath.join(normalized, name)))
            except OSError:
                continue
        return result

    def stat(self, path):
        full, normalized = self._real(path)
        try:
            return self._attrs(full, normalized)
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)

    def lstat(self, path):
        return self.stat(path)

    def canonicalize(self, path):
        _, normalized = self._real(path)
        return normalized

    def open(self, path, flags, attr):
        full, _ = self._real(path)
        try:
            fd = os.open(full, flags, 0o666)
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)
        if (flags & os.O_CREAT) and attr is not None and attr.st_mode is not None:
            try:
                os.chmod(full, stat.S_IMODE(attr.st_mode))
            except OSError:
                pass
        if flags & os.O_WRONLY:
            mode = "wb"
        elif flags & os.O_RDWR:
            mode = "r+b"
        else:
            mode = "rb"
        try:
            handle = TestSftpHandle(flags)
            handle.filename = full
            handle.readfile = os.fdopen(fd, mode)
            handle.writefile = handle.readfile
        except OSError as exc:
            os.close(fd)
            return paramiko.SFTPServer.convert_errno(exc.errno)
        return handle

    def remove(self, path):
        full, _ = self._real(path)
        try:
            os.remove(full)
            return paramiko.SFTP_OK
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)

    def rename(self, oldpath, newpath):
        old_full, _ = self._real(oldpath)
        new_full, _ = self._real(newpath)
        try:
            os.rename(old_full, new_full)
            return paramiko.SFTP_OK
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)

    def mkdir(self, path, attr):
        full, _ = self._real(path)
        try:
            os.mkdir(full, 0o777)
            if attr is not None and attr.st_mode is not None:
                os.chmod(full, stat.S_IMODE(attr.st_mode))
            return paramiko.SFTP_OK
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)

    def rmdir(self, path):
        full, _ = self._real(path)
        try:
            os.rmdir(full)
            return paramiko.SFTP_OK
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)

    def chattr(self, path, attr):
        full, _ = self._real(path)
        try:
            if attr.st_mode is not None:
                os.chmod(full, stat.S_IMODE(attr.st_mode))
            return paramiko.SFTP_OK
        except OSError as exc:
            return paramiko.SFTPServer.convert_errno(exc.errno)


class TestServer(paramiko.ServerInterface):
    def __init__(self, username, password, shell_event):
        self.username = username
        self.password = password
        self.shell_event = shell_event
        self.request_event = threading.Event()
        self.request_kind = ""
        self.exec_command = ""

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
        self.request_kind = "shell"
        self.request_event.set()
        return True

    def check_channel_exec_request(self, channel, command):
        self.exec_command = command.decode("utf-8", "replace") if isinstance(command, bytes) else str(command)
        self.request_kind = "exec"
        self.request_event.set()
        return True

    def check_channel_window_change_request(self, channel, width, height, pixelwidth, pixelheight):
        return True


def handle_client(client, host_key, args):
    transport = paramiko.Transport(client)
    transport.add_server_key(host_key)
    transport.set_subsystem_handler("sftp", paramiko.SFTPServer, TestSftpInterface)
    shell_event = threading.Event()
    server = TestServer(args.user, args.password, shell_event)
    try:
        transport.start_server(server=server)
        channel = transport.accept(20)
        if channel is None:
            return
        if not server.request_event.wait(10):
            return
        if server.request_kind == "exec":
            command = server.exec_command
            channel.sendall(f"EXEC:{command}\n".encode("utf-8"))
            if "stderr" in command:
                channel.sendall_stderr(b"EXEC-ERR\n")
            channel.send_exit_status(2 if "fail" in command else 0)
            channel.close()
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
    TestSftpInterface.ROOT = tempfile.mkdtemp(prefix="termlink-sftp-")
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
        shutil.rmtree(TestSftpInterface.ROOT, ignore_errors=True)


if __name__ == "__main__":
    main()
