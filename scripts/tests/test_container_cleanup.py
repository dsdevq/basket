"""scripts/test-backend.sh and .devclaw/verify remove every container they start, however they exit.

Intent: agents' time limits SIGKILL these runs, and each kill used to leave a postgres and an SDK container running
on the host. The first test is that reproduction.

Each test runs the real script against real Docker. PATH holds only the tools the scripts need (so `dotnet` is never
found and the SDK container path is taken) and a `docker` wrapper that labels every container for the test and runs
postgres:17-alpine with a chosen command in place of the SDK image.
"""

import fcntl
import os
import shutil
import signal
import subprocess
import tempfile
import time
import unittest
import uuid
from pathlib import Path

ROOT = Path(os.environ.get("BASKET_ROOT") or Path(__file__).resolve().parents[2])
DOCKER = shutil.which("docker")
TOOLS = (
    "bash cat chown date dirname env flock grep head id mkdir mkfifo mktemp python3 rm sed seq setsid sh sleep "
    "tail tr uname"
).split()
HANG = "sleep 600"

SHIM = """#!/bin/sh
real=@DOCKER@
case "$1" in
  buildx) exit 0 ;;
  run) ;;
  *) exec "$real" "$@" ;;
esac
shift
n=$#; image=; kind=
while [ "$n" -gt 0 ]; do
  a=$1; shift; n=$((n - 1))
  case "$a" in
    mcr.microsoft.com/dotnet/sdk:*)
      image=1
      [ "${1:-}" = chown ] && kind=chown || kind=sdk
      while [ "$n" -gt 0 ]; do shift; n=$((n - 1)); done
      set -- "$@" postgres:17-alpine ;;
    *) set -- "$@" "$a" ;;
  esac
done
case "$kind" in
  chown) set -- "$@" true ;;
  sdk) echo sdk >> "@LOG@"; set -- "$@" @SDK_COMMAND@ ;;
esac
exec "$real" run --label "@LABEL@" "$@"
"""


def docker_available():
    return DOCKER is not None and subprocess.run([DOCKER, "info"], capture_output=True).returncode == 0


@unittest.skipUnless(docker_available() or os.environ.get("CI"), "needs a Docker daemon")
class Cases:
    command = None

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="basket-cleanup-test-"))
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.label = "basket-cleanup-test=" + uuid.uuid4().hex
        self.addCleanup(self.remove_containers)
        self.repo = self.tmp / "repo"
        shutil.copytree(ROOT / "scripts", self.repo / "scripts", ignore=shutil.ignore_patterns("tests", "__pycache__"))
        # verify runs this directory's tests itself; the copy gets a trivial one instead of recursing.
        (self.repo / "scripts/tests").mkdir()
        (self.repo / "scripts/tests/test_nothing.py").write_text(
            "import unittest\nclass T(unittest.TestCase):\n    def test_nothing(self): pass\n"
        )
        (self.repo / ".devclaw").mkdir()
        shutil.copy2(ROOT / ".devclaw/verify", self.repo / ".devclaw/verify")
        shutil.copy2(ROOT / "global.json", self.repo / "global.json")
        (self.repo / "pc-reader").mkdir()
        (self.repo / "frontend").mkdir()
        self.bin = self.tmp / "bin"
        self.bin.mkdir()
        for tool in TOOLS:
            os.symlink(shutil.which(tool), self.bin / tool)
        for tool in ("npm", "npx"):
            os.symlink(shutil.which("true"), self.bin / tool)
        self.sdk_log = self.tmp / "sdk-starts"
        self.sdk_log.touch()
        self.proc = None
        self.addCleanup(self.kill_run)

    def start(self, sdk_command):
        shim = self.bin / "docker"
        text = SHIM
        for key, value in {
            "@DOCKER@": DOCKER, "@LOG@": str(self.sdk_log), "@LABEL@": self.label, "@SDK_COMMAND@": sdk_command,
        }.items():
            text = text.replace(key, value)
        shim.write_text(text)
        shim.chmod(0o755)
        env = {"PATH": str(self.bin), "HOME": str(self.tmp), "NM_HEAVY_LOCK_DIR": str(self.tmp),
               "NODE_AUTH_TOKEN": "unused", "VERIFY_SCREENS": "0"}
        for key in ("DOCKER_HOST", "DOCKER_CONFIG"):
            if key in os.environ:
                env[key] = os.environ[key]
        self.output = open(self.tmp / "output", "w+")
        self.addCleanup(self.output.close)
        self.proc = subprocess.Popen(self.command, cwd=self.repo, env=env, start_new_session=True,
                                     stdin=subprocess.DEVNULL, stdout=self.output, stderr=subprocess.STDOUT)

    def kill_run(self):
        if self.proc:
            try:
                os.killpg(self.proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            self.proc.wait()

    def containers(self, *args):
        out = subprocess.check_output(
            [DOCKER, "ps", "--no-trunc", "--filter", "label=" + self.label, "--format", "{{.ID}} {{.Image}} {{.Command}}", *args],
            text=True)
        return out.splitlines()

    def remove_containers(self):
        ids = [line.split()[0] for line in self.containers("-a")]
        if ids:
            subprocess.run([DOCKER, "rm", "-f", "-v", *ids], capture_output=True)

    def script_output(self):
        return (self.tmp / "output").read_text()

    def wait_for_sdk_container(self):
        deadline = time.time() + 120
        while time.time() < deadline:
            running = self.containers()
            if len(running) == 2 and any("sleep" in line for line in running):
                return
            self.assertIsNone(self.proc.poll(), "the script ended early:\n" + self.script_output())
            time.sleep(0.5)
        self.fail("postgres and the SDK container never both ran:\n" + self.script_output())

    def assert_no_containers(self, within):
        deadline = time.time() + within
        while (left := self.containers("-a")) and time.time() < deadline:
            time.sleep(0.5)
        self.assertEqual(left, [], f"containers still there {within}s later")

    def test_sigkill_of_the_process_group(self):
        self.start(HANG)
        self.wait_for_sdk_container()
        os.killpg(self.proc.pid, signal.SIGKILL)
        self.proc.wait()
        self.assert_no_containers(within=30)

    def test_sigkill_of_the_script_alone(self):
        self.start(HANG)
        self.wait_for_sdk_container()
        os.kill(self.proc.pid, signal.SIGKILL)
        self.proc.wait()
        self.assert_no_containers(within=30)

    def test_term_exits_without_waiting_for_the_sdk_container(self):
        self.start(HANG)
        self.wait_for_sdk_container()
        os.kill(self.proc.pid, signal.SIGTERM)
        self.assertEqual(self.proc.wait(timeout=30), 143)
        self.assert_no_containers(within=0)

    def test_ctrl_c(self):
        self.start(HANG)
        self.wait_for_sdk_container()
        os.killpg(self.proc.pid, signal.SIGINT)
        self.assertEqual(self.proc.wait(timeout=30), 130)
        self.assert_no_containers(within=0)

    def test_green_run(self):
        self.start("true")
        self.assertEqual(self.proc.wait(timeout=180), 0, self.script_output())
        self.assert_no_containers(within=0)

    def test_red_run(self):
        self.start("false")
        self.assertEqual(self.proc.wait(timeout=180), 1, self.script_output())
        self.assertTrue(self.sdk_log.read_text(), "the run failed before the SDK step:\n" + self.script_output())
        self.assert_no_containers(within=0)


class TestBackendScript(Cases, unittest.TestCase):
    command = ["sh", "scripts/test-backend.sh"]

    def test_sigkill_while_queued_for_a_heavy_slot_starts_no_sdk_container(self):
        locks = [open(self.tmp / f"nm-heavy.{n}.lock", "w") for n in (1, 2)]
        for lock in locks:
            self.addCleanup(lock.close)
            fcntl.flock(lock, fcntl.LOCK_EX)
        self.start(HANG)
        deadline = time.time() + 120
        # nm-heavy-slot.sh polls with `sleep 5` only once it has found both slots taken.
        while not self.queued():
            self.assertLess(time.time(), deadline, "never queued for a slot:\n" + self.script_output())
            time.sleep(0.5)
        os.kill(self.proc.pid, signal.SIGKILL)
        self.proc.wait()
        self.assert_no_containers(within=30)
        for lock in locks:
            fcntl.flock(lock, fcntl.LOCK_UN)
        deadline = time.time() + 30
        while self.queued():
            self.assertLess(time.time(), deadline, "the orphaned slot wrapper never finished")
            time.sleep(0.5)
        self.assertEqual(self.sdk_log.read_text(), "")

    def queued(self):
        for entry in Path("/proc").iterdir():
            try:
                if entry.name.isdigit() and b"nm-heavy-slot.sh" in (entry / "cmdline").read_bytes():
                    if os.readlink(entry / "cwd") == str(self.repo):
                        return True
            except OSError:
                pass
        return False


class TestDevclawVerify(Cases, unittest.TestCase):
    command = ["bash", ".devclaw/verify"]


if __name__ == "__main__":
    unittest.main()
