using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

public static class NhaKinhCertificateGenerator
{
    public static bool Generate(string directory, string ip)
    {
        string caKeyPath = Path.Combine(directory, "ca.key");
        string caCertPath = Path.Combine(directory, "ca.crt");
        string serverKeyPath = Path.Combine(directory, "server.key");
        string serverCertPath = Path.Combine(directory, "server.crt");
        bool hasCaKey = File.Exists(caKeyPath);
        bool hasCaCert = File.Exists(caCertPath);

        if (hasCaKey != hasCaCert)
        {
            throw new InvalidOperationException("CA files are incomplete. Restore both ca.key and ca.crt before continuing.");
        }

        using (RSA caRsa = new RSACryptoServiceProvider(2048))
        {
            X509Certificate2 caCertificate;
            bool createdCa = !hasCaKey;

            if (createdCa)
            {
                CertificateRequest caRequest = new CertificateRequest(
                    new X500DistinguishedName("CN=NhaKinh IoT Lab CA, O=VJU BCSE"),
                    caRsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);
                caRequest.CertificateExtensions.Add(
                    new X509BasicConstraintsExtension(true, false, 0, true));
                caRequest.CertificateExtensions.Add(
                    new X509KeyUsageExtension(
                        X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
                        true));

                DateTimeOffset now = DateTimeOffset.UtcNow;
                caCertificate = caRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(3650));
                File.WriteAllText(caKeyPath, ToPem("RSA PRIVATE KEY", EncodeRsaPrivateKey(caRsa.ExportParameters(true))), new UTF8Encoding(false));
                File.WriteAllText(caCertPath, ToPem("CERTIFICATE", caCertificate.RawData), new UTF8Encoding(false));
                string firmwareHeaderPath = Path.GetFullPath(
                    Path.Combine(directory, "..", "..", "firmware", "src", "ca_cert.h"));
                string firmwareHeader =
                    "#pragma once" + Environment.NewLine +
                    "// CA của broker nhà kính, sinh bằng mqtt_broker/tls/ca-header.sh. ESP32 dùng để xác minh máy chủ MQTT (TLS)." + Environment.NewLine +
                    "static const char CA_CERT[] = R\"PEM(" + Environment.NewLine +
                    ToPem("CERTIFICATE", caCertificate.RawData) +
                    ")PEM\";" + Environment.NewLine;
                File.WriteAllText(firmwareHeaderPath, firmwareHeader, new UTF8Encoding(false));
            }
            else
            {
                caRsa.ImportParameters(ReadRsaPrivateKey(caKeyPath));
                caCertificate = new X509Certificate2(ReadPem(caCertPath, "CERTIFICATE"));
                EnsureMatchingCaKey(caRsa, caCertificate);
            }

            using (caCertificate)
            using (RSA serverRsa = new RSACryptoServiceProvider(2048))
            {
                CertificateRequest serverRequest = new CertificateRequest(
                    new X500DistinguishedName("CN=" + ip + ", O=VJU BCSE"),
                    serverRsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);
                serverRequest.CertificateExtensions.Add(
                    new X509BasicConstraintsExtension(false, false, 0, true));
                serverRequest.CertificateExtensions.Add(
                    new X509KeyUsageExtension(
                        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                        true));
                serverRequest.CertificateExtensions.Add(
                    new X509EnhancedKeyUsageExtension(
                        new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") },
                        false));

                SubjectAlternativeNameBuilder alternativeNames = new SubjectAlternativeNameBuilder();
                IPAddress address = IPAddress.Parse(ip);
                alternativeNames.AddDnsName(ip);
                alternativeNames.AddIpAddress(address);
                alternativeNames.AddDnsName(Environment.MachineName + ".local");
                alternativeNames.AddDnsName("localhost");
                alternativeNames.AddIpAddress(IPAddress.Loopback);
                serverRequest.CertificateExtensions.Add(alternativeNames.Build());

                byte[] serialNumber = new byte[16];
                using (RandomNumberGenerator random = new RNGCryptoServiceProvider())
                {
                    random.GetBytes(serialNumber);
                }
                serialNumber[0] = (byte)((serialNumber[0] & 0x7f) | 0x01);

                DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
                X509SignatureGenerator signer = X509SignatureGenerator.CreateForRSA(
                    caRsa,
                    RSASignaturePadding.Pkcs1);
                using (X509Certificate2 serverCertificate = serverRequest.Create(
                    caCertificate.SubjectName,
                    signer,
                    notBefore,
                    notBefore.AddDays(825),
                    serialNumber))
                {
                    File.WriteAllText(
                        serverKeyPath,
                        ToPem("RSA PRIVATE KEY", EncodeRsaPrivateKey(serverRsa.ExportParameters(true))),
                        new UTF8Encoding(false));
                    File.WriteAllText(
                        serverCertPath,
                        ToPem("CERTIFICATE", serverCertificate.RawData),
                        new UTF8Encoding(false));
                }
            }

            return createdCa;
        }
    }

    private static void EnsureMatchingCaKey(RSA privateKey, X509Certificate2 certificate)
    {
        RSA publicKey = certificate.PublicKey.Key as RSA;
        if (publicKey == null)
        {
            throw new InvalidOperationException("The CA certificate does not contain an RSA public key.");
        }

        using (publicKey)
        {
            RSAParameters privateParameters = privateKey.ExportParameters(false);
            RSAParameters publicParameters = publicKey.ExportParameters(false);
            if (!EqualBytes(privateParameters.Modulus, publicParameters.Modulus) ||
                !EqualBytes(privateParameters.Exponent, publicParameters.Exponent))
            {
                throw new InvalidOperationException("ca.key does not match ca.crt.");
            }
        }
    }

    private static bool EqualBytes(byte[] left, byte[] right)
    {
        if (left == null || right == null || left.Length != right.Length)
        {
            return false;
        }

        int difference = 0;
        for (int i = 0; i < left.Length; i++)
        {
            difference |= left[i] ^ right[i];
        }
        return difference == 0;
    }

    private static RSAParameters ReadRsaPrivateKey(string path)
    {
        string pem = File.ReadAllText(path);
        Match match = Regex.Match(
            pem,
            "-----BEGIN (RSA PRIVATE KEY|PRIVATE KEY)-----\\s*(.*?)\\s*-----END \\1-----",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            throw new InvalidDataException("ca.key is not a supported PEM RSA private key.");
        }

        byte[] der = Convert.FromBase64String(Regex.Replace(match.Groups[2].Value, "\\s", ""));
        int rootOffset = 0;
        byte[] root = ReadElement(der, ref rootOffset, 0x30);
        if (rootOffset != der.Length)
        {
            throw new InvalidDataException("Invalid trailing data in ca.key.");
        }

        int offset = 0;
        ReadElement(root, ref offset, 0x02);
        if (offset >= root.Length)
        {
            throw new InvalidDataException("Invalid RSA private key.");
        }

        if (root[offset] == 0x30)
        {
            byte[] algorithm = ReadElement(root, ref offset, 0x30);
            int algorithmOffset = 0;
            byte[] oid = ReadElement(algorithm, ref algorithmOffset, 0x06);
            if (!EqualBytes(oid, new byte[] { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01 }))
            {
                throw new InvalidDataException("ca.key is not an RSA PKCS#8 private key.");
            }
            byte[] privateKey = ReadElement(root, ref offset, 0x04);
            return ParsePkcs1(privateKey);
        }

        byte[] pkcs1 = new byte[root.Length - offset];
        Buffer.BlockCopy(root, offset, pkcs1, 0, pkcs1.Length);
        return ParsePkcs1Content(pkcs1);
    }

    private static RSAParameters ParsePkcs1(byte[] der)
    {
        int offset = 0;
        byte[] content = ReadElement(der, ref offset, 0x30);
        if (offset != der.Length)
        {
            throw new InvalidDataException("Invalid trailing data in RSA private key.");
        }
        return ParsePkcs1Content(content);
    }

    private static RSAParameters ParsePkcs1Content(byte[] content)
    {
        int offset = 0;
        ReadElement(content, ref offset, 0x02);
        byte[][] values = new byte[8][];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = Normalize(ReadElement(content, ref offset, 0x02));
        }
        if (offset != content.Length)
        {
            throw new InvalidDataException("Invalid RSA private key structure.");
        }

        return new RSAParameters
        {
            Modulus = values[0],
            Exponent = values[1],
            D = values[2],
            P = values[3],
            Q = values[4],
            DP = values[5],
            DQ = values[6],
            InverseQ = values[7]
        };
    }

    private static byte[] ReadElement(byte[] data, ref int offset, byte expectedTag)
    {
        if (offset + 2 > data.Length || data[offset++] != expectedTag)
        {
            throw new InvalidDataException("Invalid DER structure in CA key or certificate.");
        }

        int firstLength = data[offset++];
        int length;
        if ((firstLength & 0x80) == 0)
        {
            length = firstLength;
        }
        else
        {
            int lengthBytes = firstLength & 0x7f;
            if (lengthBytes == 0 || lengthBytes > 4 || offset + lengthBytes > data.Length)
            {
                throw new InvalidDataException("Invalid DER length.");
            }
            length = 0;
            for (int i = 0; i < lengthBytes; i++)
            {
                length = checked((length << 8) | data[offset++]);
            }
        }

        if (length < 0 || offset + length > data.Length)
        {
            throw new InvalidDataException("Truncated DER data.");
        }

        byte[] value = new byte[length];
        Buffer.BlockCopy(data, offset, value, 0, length);
        offset += length;
        return value;
    }

    private static byte[] Normalize(byte[] value)
    {
        int start = 0;
        while (start < value.Length - 1 && value[start] == 0)
        {
            start++;
        }

        byte[] normalized = new byte[value.Length - start];
        Buffer.BlockCopy(value, start, normalized, 0, normalized.Length);
        return normalized;
    }

    private static byte[] EncodeRsaPrivateKey(RSAParameters parameters)
    {
        List<byte[]> integers = new List<byte[]>();
        integers.Add(EncodeInteger(new byte[] { 0 }));
        integers.Add(EncodeInteger(parameters.Modulus));
        integers.Add(EncodeInteger(parameters.Exponent));
        integers.Add(EncodeInteger(parameters.D));
        integers.Add(EncodeInteger(parameters.P));
        integers.Add(EncodeInteger(parameters.Q));
        integers.Add(EncodeInteger(parameters.DP));
        integers.Add(EncodeInteger(parameters.DQ));
        integers.Add(EncodeInteger(parameters.InverseQ));
        return EncodeElement(0x30, Concatenate(integers));
    }

    private static byte[] EncodeInteger(byte[] value)
    {
        byte[] normalized = Normalize(value);
        if ((normalized[0] & 0x80) == 0)
        {
            return EncodeElement(0x02, normalized);
        }

        byte[] positive = new byte[normalized.Length + 1];
        Buffer.BlockCopy(normalized, 0, positive, 1, normalized.Length);
        return EncodeElement(0x02, positive);
    }

    private static byte[] EncodeElement(byte tag, byte[] value)
    {
        List<byte> result = new List<byte>();
        result.Add(tag);
        if (value.Length < 128)
        {
            result.Add((byte)value.Length);
        }
        else
        {
            int length = value.Length;
            List<byte> lengthBytes = new List<byte>();
            while (length > 0)
            {
                lengthBytes.Insert(0, (byte)(length & 0xff));
                length >>= 8;
            }
            result.Add((byte)(0x80 | lengthBytes.Count));
            result.AddRange(lengthBytes);
        }
        result.AddRange(value);
        return result.ToArray();
    }

    private static byte[] Concatenate(IEnumerable<byte[]> values)
    {
        List<byte> result = new List<byte>();
        foreach (byte[] value in values)
        {
            result.AddRange(value);
        }
        return result.ToArray();
    }

    private static byte[] ReadPem(string path, string label)
    {
        string pem = File.ReadAllText(path);
        Match match = Regex.Match(
            pem,
            "-----BEGIN " + Regex.Escape(label) + "-----\\s*(.*?)\\s*-----END " + Regex.Escape(label) + "-----",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            throw new InvalidDataException(path + " is not a valid " + label + " PEM file.");
        }
        return Convert.FromBase64String(Regex.Replace(match.Groups[1].Value, "\\s", ""));
    }

    private static string ToPem(string label, byte[] der)
    {
        string base64 = Convert.ToBase64String(der);
        StringBuilder pem = new StringBuilder();
        pem.Append("-----BEGIN ").Append(label).AppendLine("-----");
        for (int i = 0; i < base64.Length; i += 64)
        {
            pem.AppendLine(base64.Substring(i, Math.Min(64, base64.Length - i)));
        }
        pem.Append("-----END ").Append(label).AppendLine("-----");
        return pem.ToString();
    }
}
