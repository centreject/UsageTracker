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

        /// <summary>data에 대한 서명(Base64 텍스트, 앞뒤 공백 허용)이 공개키와 맞는지.</summary>
        public static bool Verify(byte[] data, string signatureBase64, string publicKeyXml = PublicKeyXml)
        {
            if (data == null || string.IsNullOrWhiteSpace(signatureBase64)) return false;
            byte[] sig;
            try { sig = Convert.FromBase64String(signatureBase64.Trim()); }
            catch (FormatException) { return false; }
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(publicKeyXml);
                return rsa.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }
    }
}
