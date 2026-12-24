"""An unavailable test model must not strand the Windows fixture or request more decisions."""
import contextlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import Mock, patch

import LocalAgent


class DriverFailure(unittest.TestCase):
    def test_disconnect_releases_real_fixture(self):
        def start(*args, **kwargs):
            nonlocal process
            process = launch(*args, **kwargs)
            return process

        launch = subprocess.Popen
        process = None
        infer = Mock(side_effect=TimeoutError("synthetic transport deadline"))
        messages = io.StringIO()
        LocalAgent.OUTPUT.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=LocalAgent.OUTPUT) as folder, \
                patch.object(LocalAgent, "OUTPUT", Path(folder)), \
                patch.object(LocalAgent, "local_server", return_value=contextlib.nullcontext(infer)), \
                patch("LocalAgent.subprocess.Popen", side_effect=start), contextlib.redirect_stdout(messages):
            with self.assertRaisesRegex(TimeoutError, "synthetic transport deadline"):
                LocalAgent.run("4", ["min-1", "max-1"])
            self.assertEqual(infer.call_count, 1)
            self.assertEqual(process.poll(), 0)
            self.assertNotIn("Task max-1", messages.getvalue())
            log, = Path(folder).glob("*.jsonl")
            failure = json.loads(log.read_text(encoding="utf-8"))
            self.assertEqual(failure["error"], "TimeoutError")
            self.assertFalse(failure["delivered"])
            self.assertNotIn("synthetic transport deadline", log.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
