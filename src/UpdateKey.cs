using System;
using System.Security.Cryptography;

namespace UsageTracker
{
    /// <summary>
    /// 자동 업데이트 서명 확인. 릴리스의 해시 파일(.zip.sha256)에 대한 RSA-SHA256(PKCS#1 v1.5) 서명(.zip.sha256.sig, Base64)을
    /// 아래 공개키로 확인한다. 비밀키는 저장소 밖(tools\make-signing-key.ps1이 만든 파일)에만 있고, tools\package.ps1이 서명한다.
    /// 해시 파일은 zip이 깨졌는지만 알려 주므로(같은 릴리스에서 받음), 누가 만든 파일인지는 이 서명으로 확인한다.
    /// </summary>
    static class UpdateKey
    {
        public const string PublicKeyXml =
            "<RSAKeyValue><Modulus>xBAn7SKaUU96qg0ZuXW3a8Bl92cs8oqsDqHlZFDFJwDRG9H/CKBgOaWy8EbqLBzg6uu+Y9XRsIbdZ6eAIf0aafW37NbPWKqvE5vTIjJhEa2hjxCsttte0rhG8Kfb3peWojQ6Ev3eIqZxKi9xFVez+Fp3m9EDtLQWf5rO9AAfsOP7384wZ9LFkos/dX4z/WQ5KbkRnHoAHSjqXz4knosSX2aOHzHm7Puw5eAl9qlkoEF08RF1MT7FEAd+w5M7nU9tliuf4eBZycBUfR3PrLLPKGdXR5sZ2c0pOPG/u7LoNGIVO2gDJLIuKjcMyW+D25YTjNvoeCkdALIsgyXyBM6SJRmxOFeLRXUHhlpjhr2qkS6arp9gCLNrT+C2aUnxR7zGik/Ku6fUr4hT1hDFyLVOyti0KtObDQF2nPTxcXy5aDgZuJ8kSut+GhHF90FfHAsrQg7TbfnHyz9KP/xe44obfFLiJoiT+poxn/vROBkeYGXzR/s0FchgGusd4cUlMQxp</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        /// <summary>
        /// 예비 공개키. 짝인 비밀키는 주 비밀키와 따로(오프라인) 보관한다. 주 비밀키를 잃으면 이 키로 서명한 릴리스로
        /// 자동 업데이트를 이어 가고, 그 릴리스에서 새 예비 키를 넣는다 (사용자가 손으로 다시 설치하지 않아도 됨).
        /// </summary>
        public const string BackupPublicKeyXml =
            "<RSAKeyValue><Modulus>zpoE7HOltuu3jzRILwL2TUIQfuUR9GJPFhtFbLlQQt6QeLbiOt7YqnA7XSDp/7Fl9TFTx+9YcSGIvROACCrlGmG0+HA7yW4/y+7Mc5RU03nU953F9hwCeVm6WfETGElKypjxV9YsYB6QJi72XDWtQRRIhx62VtnB+fnYlM9WgeRbhVymFIWziqs2T1fCGhKI4WmPk+3GD8EXUVIbZenW56iIDNY1TsBC38kWrsVRjHFPBmVyegY1PTITTBf31rfuUIgzRLo9dbCWZv+zSP0efXbDCmkplUqFI8VxGzQgc8f9i/5SLdFaoLTzGgA7RUexcxsJ5BuFsTbt8kr8sU6I2I3iiDVDAnFnizjrNd1BqthUFuWeFuD0p+8QhxWEln9i6TI0fgBfzefQueRD0fNVgObEJPEpcGucg/WfO2XGBKMTTZMcYz2uE/V2Ip/am+diA+FP11xoYGObvQNYRHkvHm91zZ9hGPZuKwVCzVVqftQ+3lSTGRPnOnRQRyY6YKtR</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        static readonly string[] BuiltInKeys = { PublicKeyXml, BackupPublicKeyXml };

        /// <summary>
        /// data에 대한 서명(Base64 텍스트, 앞뒤 공백 허용)이 공개키와 맞는지.
        /// publicKeyXml을 주지 않으면 내장 키(주·예비) 중 하나와 맞으면 통과.
        /// </summary>
        public static bool Verify(byte[] data, string signatureBase64, string publicKeyXml = null)
        {
            return VerifyAny(data, signatureBase64, publicKeyXml != null ? new[] { publicKeyXml } : BuiltInKeys);
        }

        internal static bool VerifyAny(byte[] data, string signatureBase64, string[] publicKeys)
        {
            if (data == null || string.IsNullOrWhiteSpace(signatureBase64)) return false;
            byte[] sig;
            try { sig = Convert.FromBase64String(signatureBase64.Trim()); }
            catch (FormatException) { return false; }
            foreach (var key in publicKeys)
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(key);
                    if (rsa.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return true;
                }
            return false;
        }
    }
}
