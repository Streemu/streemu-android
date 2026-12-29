using System.Buffers.Binary;
using System.IO.Compression;

namespace Streemu.Emotes;

/// <summary>
/// PNG com paleta (tipo de cor 3, 8 bits, até 256 cores com alfa, sem pontilhado): corte mediano seguido de k-means, com a cor multiplicada pelo alfa.
/// Uma paleta para a imagem inteira, para os quadros de uma tira não piscarem. O Android não grava PNG com paleta, e sem ela a tira não cabe no teto.
/// </summary>
public static class PngComPaleta
{
    struct Cor { public float R, G, B, A, Peso; public uint Balde; }

    sealed class Grupo
    {
        public required Cor[] Itens;
        public float R, G, B, A, Peso, Erro;
        public int Canal;
    }

    static float Canal(in Cor c, int k) => k switch { 0 => c.R, 1 => c.G, 2 => c.B, _ => c.A };

    static Grupo Medir(Cor[] itens)
    {
        double r = 0, g = 0, b = 0, a = 0, peso = 0;
        foreach (var x in itens) { peso += x.Peso; r += x.R * (double)x.Peso; g += x.G * (double)x.Peso; b += x.B * (double)x.Peso; a += x.A * (double)x.Peso; }
        r /= peso; g /= peso; b /= peso; a /= peso;
        double vr = 0, vg = 0, vb = 0, va = 0;
        foreach (var x in itens) { vr += (x.R - r) * (x.R - r) * x.Peso; vg += (x.G - g) * (x.G - g) * x.Peso; vb += (x.B - b) * (x.B - b) * x.Peso; va += (x.A - a) * (x.A - a) * x.Peso; }
        double maior = Math.Max(Math.Max(vr, vg), Math.Max(vb, va));
        int canal = vr == maior ? 0 : vg == maior ? 1 : vb == maior ? 2 : 3;
        return new Grupo { Itens = itens, R = (float)r, G = (float)g, B = (float)b, A = (float)a, Peso = (float)peso, Canal = canal, Erro = itens.Length > 1 ? (float)(vr + vg + vb + va) : 0 };
    }

    static (byte[] Paleta, byte[] Indices) Quantizar(byte[] rgba, int maximo)
    {
        int pixels = rgba.Length / 4;
        var chaves = new uint[pixels];
        var contagem = new Dictionary<uint, int>();
        for (int i = 0, j = 0; i < pixels; i++, j += 4)
        {
            uint chave = rgba[j + 3] == 0 ? 0 : (uint)(rgba[j] | rgba[j + 1] << 8 | rgba[j + 2] << 16 | rgba[j + 3] << 24);
            chaves[i] = chave;
            contagem[chave] = contagem.GetValueOrDefault(chave) + 1;
        }
        // foto tem centenas de milhares de cores: agrupa pelos 5 bits altos antes (imperceptível com 256 de paleta) para não travar
        bool agrupar = contagem.Count > 32768;
        uint Balde(uint c) => agrupar && c != 0 ? c & 0xf8f8f8f8u : c;
        var somas = new Dictionary<uint, (double R, double G, double B, double A, double Peso)>();
        foreach (var (chave, peso) in contagem)
        {
            if (chave == 0) continue;
            uint a = chave >> 24, b = Balde(chave);
            double m = a / 255.0 * peso;
            var s = somas.GetValueOrDefault(b);
            somas[b] = (s.R + (chave & 255) * m, s.G + ((chave >> 8) & 255) * m, s.B + ((chave >> 16) & 255) * m, s.A + (double)a * peso, s.Peso + peso);
        }
        var cores = somas.Select(x => new Cor
        {
            Balde = x.Key, Peso = (float)x.Value.Peso, R = (float)(x.Value.R / x.Value.Peso), G = (float)(x.Value.G / x.Value.Peso),
            B = (float)(x.Value.B / x.Value.Peso), A = (float)(x.Value.A / x.Value.Peso),
        }).ToArray();
        bool transparente = contagem.ContainsKey(0);
        int vagas = Math.Max(1, maximo - (transparente ? 1 : 0));

        List<(float R, float G, float B, float A)> centros;
        if (cores.Length <= vagas) centros = cores.Select(c => (c.R, c.G, c.B, c.A)).ToList();
        else
        {
            var grupos = new List<Grupo> { Medir(cores) };
            while (grupos.Count < vagas)
            {
                int pior = 0;
                for (int i = 1; i < grupos.Count; i++) if (grupos[i].Erro > grupos[pior].Erro) pior = i;
                var alvo = grupos[pior];
                if (alvo.Erro == 0) break;
                var itens = alvo.Itens.OrderBy(x => Canal(x, alvo.Canal)).ToArray();
                int corte = 0;
                for (double soma = 0; corte < itens.Length - 1; corte++) { soma += itens[corte].Peso; if (soma >= alvo.Peso / 2) break; }
                corte = Math.Clamp(corte + 1, 1, itens.Length - 1);
                grupos[pior] = Medir(itens[..corte]);
                grupos.Insert(pior + 1, Medir(itens[corte..]));
            }
            centros = grupos.Select(g => (g.R, g.G, g.B, g.A)).ToList();
        }

        int MaisPerto(in Cor c)
        {
            int melhor = 0;
            float distancia = float.MaxValue;
            for (int i = 0; i < centros.Count; i++)
            {
                var p = centros[i];
                float r = c.R - p.R, g = c.G - p.G, b = c.B - p.B, a = c.A - p.A;
                float d = r * r + g * g + b * b + 1.5f * a * a;
                if (d < distancia) { distancia = d; melhor = i; }
            }
            return melhor;
        }
        if (cores.Length > vagas)
        {
            for (int volta = 0; volta < 4; volta++)
            {
                var novo = new (double R, double G, double B, double A, double Peso)[centros.Count];
                foreach (var x in cores)
                {
                    ref var s = ref novo[MaisPerto(x)];
                    s = (s.R + x.R * (double)x.Peso, s.G + x.G * (double)x.Peso, s.B + x.B * (double)x.Peso, s.A + x.A * (double)x.Peso, s.Peso + x.Peso);
                }
                for (int i = 0; i < centros.Count; i++)
                    if (novo[i].Peso > 0) centros[i] = ((float)(novo[i].R / novo[i].Peso), (float)(novo[i].G / novo[i].Peso), (float)(novo[i].B / novo[i].Peso), (float)(novo[i].A / novo[i].Peso));
            }
        }

        // paleta de volta em cor direta; as entradas com alfa vêm primeiro para o tRNS ficar curto
        var entradas = centros.Select((c, i) =>
        {
            int a = (int)MathF.Round(c.A, MidpointRounding.AwayFromZero);
            if (a >= 250) a = 255; // o que era opaco continua opaco
            byte Direta(float v) => a == 0 ? (byte)0 : (byte)Math.Min(255, MathF.Round(v * 255 / c.A, MidpointRounding.AwayFromZero));
            return (Origem: i, R: Direta(c.R), G: Direta(c.G), B: Direta(c.B), A: (byte)a);
        }).ToList();
        if (transparente) entradas.Add((-1, 0, 0, 0, 0));
        entradas = entradas.OrderBy(e => e.A).ToList();
        if (entradas.Count == 0) entradas.Add((-1, 0, 0, 0, 0));
        var posicao = entradas.Select((e, i) => (e.Origem, i)).ToDictionary(x => x.Origem, x => (byte)x.i);
        var porBalde = cores.ToDictionary(x => x.Balde, x => posicao[MaisPerto(x)]);
        var indices = new byte[pixels];
        for (int i = 0; i < pixels; i++) indices[i] = chaves[i] == 0 ? posicao[-1] : porBalde[Balde(chaves[i])];
        var paleta = new byte[entradas.Count * 4];
        for (int i = 0; i < entradas.Count; i++) (paleta[i * 4], paleta[i * 4 + 1], paleta[i * 4 + 2], paleta[i * 4 + 3]) = (entradas[i].R, entradas[i].G, entradas[i].B, entradas[i].A);
        return (paleta, indices);
    }

    static readonly uint[] Crc = TabelaDeCrc();

    static uint[] TabelaDeCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    static void Bloco(Stream s, string tipo, ReadOnlySpan<byte> dados)
    {
        var tudo = new byte[12 + dados.Length];
        BinaryPrimitives.WriteUInt32BigEndian(tudo, (uint)dados.Length);
        for (int i = 0; i < 4; i++) tudo[4 + i] = (byte)tipo[i];
        dados.CopyTo(tudo.AsSpan(8));
        uint c = 0xffffffff;
        for (int i = 4; i < 8 + dados.Length; i++) c = Crc[(c ^ tudo[i]) & 255] ^ (c >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(tudo.AsSpan(8 + dados.Length), c ^ 0xffffffff);
        s.Write(tudo);
    }

    static byte[] Comprimir(byte[] dados)
    {
        var saida = new MemoryStream();
        using (var z = new ZLibStream(saida, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(dados);
        return saida.ToArray();
    }

    /// <summary>Linhas com o filtro na frente. <paramref name="escolher"/>: em cada linha, o de menor soma absoluta; senão nenhum (quase sempre o melhor para paleta).</summary>
    static byte[] Filtrar(byte[] indices, int largura, int altura, bool escolher)
    {
        var saida = new byte[(largura + 1) * altura];
        var tentativa = new byte[largura];
        for (int y = 0; y < altura; y++)
        {
            int inicio = y * (largura + 1), linha = y * largura;
            if (!escolher) { Buffer.BlockCopy(indices, linha, saida, inicio + 1, largura); continue; }
            int melhor = int.MaxValue;
            for (int filtro = 0; filtro <= 4; filtro++)
            {
                int soma = 0;
                for (int x = 0; x < largura; x++)
                {
                    int a = x > 0 ? indices[linha + x - 1] : 0;
                    int b = y > 0 ? indices[linha - largura + x] : 0;
                    int c = x > 0 && y > 0 ? indices[linha - largura + x - 1] : 0;
                    int previsto = filtro switch { 1 => a, 2 => b, 3 => (a + b) >> 1, 4 => Paeth(a, b, c), _ => 0 };
                    byte v = (byte)(indices[linha + x] - previsto);
                    tentativa[x] = v;
                    soma += v < 128 ? v : 256 - v;
                }
                if (soma < melhor) { melhor = soma; saida[inicio] = (byte)filtro; Buffer.BlockCopy(tentativa, 0, saida, inicio + 1, largura); }
            }
        }
        return saida;
        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    /// <param name="rgba">Alfa direto (não multiplicado).</param>
    public static byte[] Codificar(byte[] rgba, int largura, int altura, int cores = 256)
    {
        var (paleta, indices) = Quantizar(rgba, Math.Clamp(cores, 2, 256));
        int n = paleta.Length / 4;
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)largura);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)altura);
        ihdr[8] = 8;
        ihdr[9] = 3;
        var plte = new byte[n * 3];
        var trns = new List<byte>();
        for (int i = 0; i < n; i++)
        {
            Buffer.BlockCopy(paleta, i * 4, plte, i * 3, 3);
            if (paleta[i * 4 + 3] < 255) trns.Add(paleta[i * 4 + 3]);
        }
        var semFiltro = Comprimir(Filtrar(indices, largura, altura, false));
        var comFiltro = Comprimir(Filtrar(indices, largura, altura, true));
        var s = new MemoryStream();
        s.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Bloco(s, "IHDR", ihdr);
        Bloco(s, "PLTE", plte);
        if (trns.Count > 0) Bloco(s, "tRNS", trns.ToArray());
        Bloco(s, "IDAT", comFiltro.Length < semFiltro.Length ? comFiltro : semFiltro);
        Bloco(s, "IEND", []);
        return s.ToArray();
    }
}
