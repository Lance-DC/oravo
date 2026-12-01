# Third-party notices

Oravo is released under the MIT License (see `LICENSE`). Its Windows build includes third-party
software, each under its own license. Each component's own license terms apply to its code.

## In the release zip

The zip holds these license texts in its `licenses` folder.

| Component | License |
| --- | --- |
| [.NET runtime](https://github.com/dotnet/runtime) | See `licenses/dotnet` in the zip |
| [ONNX Runtime (DirectML build)](https://github.com/microsoft/onnxruntime) | MIT |
| [DirectML](https://github.com/microsoft/DirectML) | Microsoft Software License Terms |

## Speech model (not bundled)

Oravo does not include a speech model. It downloads an NVIDIA Parakeet model, converted to ONNX by
[istupakov](https://huggingface.co/istupakov), from Hugging Face at a pinned revision. The models are
released under the
[Creative Commons Attribution 4.0 license](https://creativecommons.org/licenses/by/4.0/)
(CC-BY-4.0); see each model card on Hugging Face for the authoritative terms.

Credit: NVIDIA (Parakeet) and istupakov (ONNX conversion). Models:
[parakeet-tdt-0.6b-v2](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2) (default).
