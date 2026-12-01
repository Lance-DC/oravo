namespace Oravo.Core;

/// <summary>
/// Pinned Hugging Face repositories, revisions and SHA-256 digests of the Parakeet ONNX models. A
/// download is kept, and a model loaded, only if its files match these, so change a revision and its
/// digests together.
/// </summary>
public static class ModelCatalog
{
    public static readonly IReadOnlyDictionary<string, string> Repos = new Dictionary<string, string>
    {
        ["nemo-parakeet-tdt-0.6b-v2"] = "istupakov/parakeet-tdt-0.6b-v2-onnx",
    };

    public static readonly IReadOnlyDictionary<string, string> Revisions = new Dictionary<string, string>
    {
        ["nemo-parakeet-tdt-0.6b-v2"] = "0bbb45a3365852604aef28b538a8f066f4ccaa85",
    };

    public static readonly IReadOnlyDictionary<string, string[]> BaseFiles = new Dictionary<string, string[]>
    {
        ["nemo-parakeet-tdt-0.6b-v2"] = ["config.json", "vocab.txt", "nemo128.onnx"],
    };

    /// <summary>Files per precision variant: "int8" or "fp32".</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> VariantFiles =
        new Dictionary<string, IReadOnlyDictionary<string, string[]>>
        {
            ["nemo-parakeet-tdt-0.6b-v2"] = new Dictionary<string, string[]>
            {
                ["int8"] = ["encoder-model.int8.onnx", "decoder_joint-model.int8.onnx"],
                ["fp32"] = ["encoder-model.onnx", "encoder-model.onnx.data", "decoder_joint-model.onnx"],
            },
        };

    /// <summary>Expected SHA-256 (lowercase hex) of each file, per model.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Sha256 =
        new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["nemo-parakeet-tdt-0.6b-v2"] = new Dictionary<string, string>
            {
                ["config.json"] = "666903c76b9798caf2c210afd4f6cd60b08a8dbf9800ec8d7a3bc0d2148ac466",
                ["vocab.txt"] = "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d",
                ["nemo128.onnx"] = "a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f",
                ["encoder-model.int8.onnx"] = "3e0581fda6ab843888b51e56d7ee78b6d5bc3237ec113af1f732d1d5286aa155",
                ["decoder_joint-model.int8.onnx"] = "a449f49acd68979d418651dd2dcb737cc0f1bf0225e009e29ee326354edbf7d3",
                ["encoder-model.onnx"] = "3987bcd28175d829d12888a996a84e8f62a0e374d9ffd640662c1515adc679d3",
                ["encoder-model.onnx.data"] = "4dab7362d4874d85965045b1e41b2d61dd2cc0fb25671a7f6b3dc47bf120cc41",
                ["decoder_joint-model.onnx"] = "cbb52a07bd70ab5b67f8439d4b3cd8704b18467b4430bcacb5adabe154b8d191",
            },
        };
}
