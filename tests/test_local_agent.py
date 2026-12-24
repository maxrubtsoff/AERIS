import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

import LocalAgent


class LocalAgentPipe(unittest.TestCase):
    def test_result_is_kept_when_watchdog_closes_the_pipe(self):
        process = Mock()
        process.stdout = io.StringIO('INFER {"prompt":"p","schema":null}\n'
                                     'RESULT {"aborted":true,"success":false}\n')
        process.stdin.flush.side_effect = OSError(22, "Reader closed")
        process.stdin.close.side_effect = BrokenPipeError()
        process.poll.return_value = process.wait.return_value = 0

        def infer(_):
            return {"choices": [{"message": {"content": "{}"}}], "usage": {}}

        LocalAgent.OUTPUT.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=LocalAgent.OUTPUT) as folder, \
                patch.object(LocalAgent, "OUTPUT", Path(folder)), \
                patch.object(LocalAgent, "local_server", return_value=contextlib.nullcontext(infer)), \
                patch("LocalAgent.subprocess.Popen", return_value=process), contextlib.redirect_stdout(io.StringIO()):
            LocalAgent.run("4", ["min-1"], speaker="aidar")
            log, = Path(folder).glob("*.jsonl")
            response, result = map(json.loads, log.read_text(encoding="utf-8").splitlines())
            self.assertFalse(response["delivered"])
            self.assertEqual(result, {"aborted": True, "success": False})

    def test_messages_use_protocol_and_task_roles(self):
        row = dict(prompt="task", instructions="guide")
        self.assertEqual(LocalAgent.messages(row), [
            dict(role="system", content="guide"), dict(role="user", content="task")])
        self.assertEqual(LocalAgent.messages(dict(prompt="text")), [dict(role="user", content="text")])

    def test_system_trials_require_isolated_default_tools(self):
        for trial in ("sound-0", "arrange-1", "offers-0-42", "revision-1-42"):
            with self.assertRaisesRegex(ValueError, "--all-tools"):
                LocalAgent.run("4", [trial])

    def test_comparison_requires_a_seed(self):
        for trial in ("offers-1", "offers-1-0", "revision-0", "revision-01-4"):
            with self.assertRaisesRegex(ValueError, "LAYOUT-SEED"):
                LocalAgent.run("4", [trial], all_tools=True)

    def test_one_reply_per_line(self):
        process = Mock(stdin=io.StringIO())
        self.assertTrue(LocalAgent.deliver(process, "Строка\n2"))
        self.assertEqual(process.stdin.getvalue().splitlines(), [json.dumps("Строка\n2")])


if __name__ == "__main__":
    unittest.main()
