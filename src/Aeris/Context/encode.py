"""Local sentence vectors. The worker keeps no session index or audio state."""
from hashlib import file_digest
import json
import os
from pathlib import Path
import sys

import numpy as np
import onnxruntime as rt
from tokenizers import Tokenizer


class Encoder:
    def __init__(self):
        home = Path(os.environ["LOCALAPPDATA"]) / "AERIS/tools/paraphrase-minilm"
        spec = json.loads(Path(__file__).with_name("model.json").read_text(encoding="utf-8"))
        files = {}
        for name, digest in spec["files"].items():
            path = home / Path(name).name
            with path.open("rb") as stream:
                if file_digest(stream, "sha256").hexdigest() != digest:
                    raise ValueError("Unexpected sentence encoder file")
            files[path.suffix] = str(path)
        self.tokenizer = Tokenizer.from_file(files[".json"])
        self.tokenizer.enable_truncation(max_length=128)
        options = rt.SessionOptions()
        options.intra_op_num_threads = 1
        options.inter_op_num_threads = 1
        options.add_session_config_entry("session.intra_op.allow_spinning", "0")
        options.add_session_config_entry("session.inter_op.allow_spinning", "0")
        self.model = rt.InferenceSession(files[".onnx"], sess_options=options, providers=["CPUExecutionProvider"])
        self.names = [item.name for item in self.model.get_inputs()]

    def encode(self, text):
        # One unpadded sentence. All tokens in the hidden state participate.
        tokens = self.tokenizer.encode(text)
        inputs = {"input_ids": tokens.ids, "token_type_ids": tokens.type_ids, "attention_mask": tokens.attention_mask}
        feed = {name: np.asarray([inputs[name]], dtype=np.int64) for name in self.names}
        vector = self.model.run(None, feed)[0][0].mean(axis=0)
        norm = np.linalg.norm(vector)
        if vector.shape != (384,) or not np.isfinite(norm) or norm <= 0:
            raise ValueError("Invalid sentence vector")
        return (vector / norm).astype("<f4", copy=False)


def serve():
    encoder = Encoder()
    sys.stdout.buffer.write(b"ready\n")
    sys.stdout.buffer.flush()
    while line := sys.stdin.buffer.readline(16384):
        if not line.endswith(b"\n"):
            raise ValueError("Incomplete input")
        sys.stdout.buffer.write(encoder.encode(json.loads(line)).tobytes())
        sys.stdout.buffer.flush()
        del line


if __name__ == "__main__":
    serve()
