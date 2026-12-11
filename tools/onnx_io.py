"""Print input/output names, dtypes and shapes of ONNX models."""

import sys

import onnxruntime as ort


def main(paths):
    for path in paths:
        sess = ort.InferenceSession(path, providers=["CPUExecutionProvider"])
        print(f"== {path}")
        for kind, items in (("in ", sess.get_inputs()), ("out", sess.get_outputs())):
            for item in items:
                print(f"  {kind} {item.name:<16} {item.type:<20} {item.shape}")


if __name__ == "__main__":
    main(sys.argv[1:])
