namespace Streemu.Emotes;

/// <summary>
/// Os quadros de um GIF já compostos, como o navegador os toca. O Android não entrega os quadros de uma animação (só toca), e o emote precisa deles para virar tira.
/// Duas passadas: a primeira só mede o tempo (sem decodificar); a segunda compõe e guarda os quadros que o plano escolheu.
/// </summary>
public static class GifAnimado
{
    /// <summary>Onde começa o primeiro bloco depois do cabeçalho e da tabela global.</summary>
    static int Inicio(ReadOnlySpan<byte> b) => 13 + ((b[10] & 0x80) != 0 ? 3 * (2 << (b[10] & 7)) : 0);

    static int PularSubblocos(ReadOnlySpan<byte> b, int i)
    {
        while (i < b.Length && b[i] != 0) i += b[i] + 1;
        return i + 1;
    }

    public static bool TemMaisDeUmQuadro(ReadOnlySpan<byte> b) => b.Length >= 13 && Duracoes(b, parar: 2).Count > 1;

    /// <summary>A duração de cada quadro, em ms, sem decodificar nenhum. Passou do tempo máximo, para (o plano recusa).</summary>
    public static List<int> Duracoes(ReadOnlySpan<byte> b, int parar = int.MaxValue)
    {
        var duracoes = new List<int>();
        if (b.Length < 13) return duracoes;
        int i = Inicio(b), atraso = 0;
        long soma = 0;
        while (i < b.Length && duracoes.Count < parar)
        {
            if (b[i] == 0x21)
            {
                if (i + 7 < b.Length && b[i + 1] == 0xF9 && b[i + 2] >= 4) atraso = (b[i + 4] | b[i + 5] << 8) * 10;
                i = PularSubblocos(b, i + 2);
            }
            else if (b[i] == 0x2C && i + 10 <= b.Length)
            {
                duracoes.Add(atraso);
                soma += atraso > 10 ? atraso : 100;
                atraso = 0;
                if (duracoes.Count > 1 && soma > LimitesDeImagem.DuracaoMaxima) break;
                int flags = b[i + 9];
                i = PularSubblocos(b, i + 10 + ((flags & 0x80) != 0 ? 3 * (2 << (flags & 7)) : 0) + 1);
            }
            else break;
        }
        return duracoes;
    }

    /// <summary>
    /// Abre o GIF reamostrado. A tela de composição é reduzida por um divisor inteiro quando o arquivo é grande, para 30 quadros não estourarem a memória.
    /// </summary>
    public static FonteDeImagem Abrir(byte[] b, CancellationToken ct = default)
    {
        if (b.Length < 13) throw new ErroDeImagem(LimitesDeImagem.NaoAbre);
        int largura = b[6] | b[7] << 8, altura = b[8] | b[9] << 8;
        if (largura == 0 || altura == 0) throw new ErroDeImagem(LimitesDeImagem.NaoAbre);
        if ((long)largura * altura > LimitesDeImagem.Pixels) throw new ErroDeImagem(LimitesDeImagem.MuitosPixels);
        var plano = PlanoDeTempo.Planejar(Duracoes(b));
        int divisor = Math.Max(1, (Math.Max(largura, altura) + ConversorDeEmotes.MaiorLadoGuardado - 1) / ConversorDeEmotes.MaiorLadoGuardado);
        int cl = (largura + divisor - 1) / divisor, ca = (altura + divisor - 1) / divisor;
        var tela = new byte[cl * ca * 4];
        var prontos = new Dictionary<int, byte[]>();
        var querer = new HashSet<int>(plano.Indices);
        int ultimo = plano.Indices[^1];

        var global = (b[10] & 0x80) != 0 ? (Inicio: 13, Cores: 2 << (b[10] & 7)) : (Inicio: 0, Cores: 0);
        int i = Inicio(b), quadro = 0, descarte = 0, vazado = -1;
        while (i < b.Length && quadro <= ultimo)
        {
            ct.ThrowIfCancellationRequested();
            if (b[i] == 0x21)
            {
                if (i + 7 < b.Length && b[i + 1] == 0xF9 && b[i + 2] >= 4)
                {
                    descarte = (b[i + 3] >> 2) & 7;
                    vazado = (b[i + 3] & 1) != 0 ? b[i + 6] : -1;
                }
                i = PularSubblocos(b, i + 2);
                continue;
            }
            if (b[i] != 0x2C || i + 10 > b.Length) break;
            int x = b[i + 1] | b[i + 2] << 8, y = b[i + 3] | b[i + 4] << 8, w = b[i + 5] | b[i + 6] << 8, h = b[i + 7] | b[i + 8] << 8, flags = b[i + 9];
            if ((long)w * h > LimitesDeImagem.Pixels) throw new ErroDeImagem(LimitesDeImagem.MuitosPixels);
            i += 10;
            var tabela = global;
            if ((flags & 0x80) != 0) { tabela = (i, 2 << (flags & 7)); i += 3 * tabela.Cores; }
            if (tabela.Cores == 0 || tabela.Inicio + 3 * tabela.Cores > b.Length || i >= b.Length) break;
            var antes = descarte == 3 ? (byte[])tela.Clone() : null;
            i = Desenhar(b, i, tela, cl, ca, divisor, x, y, w, h, (flags & 0x40) != 0, tabela.Inicio, tabela.Cores, vazado);
            if (querer.Contains(quadro)) prontos[quadro] = Reduzido(tela, cl, ca);
            if (descarte == 2) Limpar(tela, cl, ca, divisor, x, y, w, h);   // como os navegadores: volta a transparente, não à cor de fundo
            else if (antes != null) antes.CopyTo(tela, 0);
            quadro++;
            descarte = 0;
            vazado = -1;
        }
        if (prontos.Count == 0) throw new ErroDeImagem(LimitesDeImagem.NaoAbre);
        // arquivo cortado no meio: os quadros que faltam repetem o último inteiro
        var lista = new List<byte[]>();
        byte[] anterior = prontos.OrderBy(p => p.Key).First().Value;
        foreach (int indice in plano.Indices)
        {
            if (prontos.TryGetValue(indice, out var q)) anterior = q;
            lista.Add(anterior);
        }
        var (ml, ma) = ConversorDeEmotes.MedidaGuardada(cl, ca);
        return new FonteDeImagem(lista, ml, ma, plano.Ms);

        static byte[] Reduzido(byte[] tela, int l, int a)
        {
            var r = ConversorDeEmotes.Reduzir(tela, l, a);
            return ReferenceEquals(r, tela) ? (byte[])tela.Clone() : r;
        }
    }

    static void Limpar(byte[] tela, int cl, int ca, int divisor, int x, int y, int w, int h)
    {
        for (int ty = (y + divisor - 1) / divisor; ty < ca && ty * divisor < y + h; ty++)
        {
            int de = (x + divisor - 1) / divisor, ate = Math.Min(cl, (x + w + divisor - 1) / divisor);
            if (ate > de) Array.Clear(tela, (ty * cl + de) * 4, (ate - de) * 4);
        }
    }

    /// <summary>Decodifica o LZW de um quadro direto na tela. Devolve onde começa o próximo bloco. Dados cortados: desenha o que der.</summary>
    static int Desenhar(byte[] b, int i, byte[] tela, int cl, int ca, int divisor, int x, int y, int w, int h, bool entrelacado, int tabela, int cores, int vazado)
    {
        int minimo = b[i++];
        if (minimo is < 2 or > 11) return PularSubblocos(b, i);
        int limpar = 1 << minimo, fim = limpar + 1;
        Span<short> anterior = stackalloc short[4096];
        Span<byte> ultimo = stackalloc byte[4096];
        Span<byte> primeiro = stackalloc byte[4096];
        Span<byte> pilha = stackalloc byte[4097];
        for (int c = 0; c < limpar; c++) { ultimo[c] = primeiro[c] = (byte)c; anterior[c] = -1; }
        int livre = fim + 1, bits = minimo + 1, previo = -1;
        int bloco = 0, acumulado = 0, tem = 0;
        long total = (long)w * h, escritos = 0;
        int px = 0, linha = 0, passada = 0;

        while (escritos < total)
        {
            while (tem < bits)
            {
                if (bloco == 0)
                {
                    if (i >= b.Length || b[i] == 0) goto acabou;
                    bloco = b[i++];
                }
                if (i >= b.Length) goto acabou;
                acumulado |= b[i++] << tem;
                tem += 8;
                bloco--;
            }
            int codigo = acumulado & ((1 << bits) - 1);
            acumulado >>= bits;
            tem -= bits;
            if (codigo == limpar) { livre = fim + 1; bits = minimo + 1; previo = -1; continue; }
            if (codigo == fim || codigo > livre || (codigo == livre && previo < 0)) break;

            int n = 0, atual = codigo;
            if (codigo == livre) { pilha[n++] = primeiro[previo]; atual = previo; }
            while (atual >= limpar) { pilha[n++] = ultimo[atual]; atual = anterior[atual]; }
            pilha[n++] = (byte)atual;
            if (previo >= 0 && livre < 4096)
            {
                anterior[livre] = (short)previo;
                ultimo[livre] = (byte)atual;
                primeiro[livre] = primeiro[previo];
                livre++;
                if (livre == 1 << bits && bits < 12) bits++;
            }
            previo = codigo;

            while (n > 0 && escritos < total)
            {
                int cor = pilha[--n];
                int tx = x + px, ty = y + linha;
                if (cor != vazado && cor < cores && tx % divisor == 0 && ty % divisor == 0 && tx / divisor < cl && ty / divisor < ca)
                {
                    int o = (ty / divisor * cl + tx / divisor) * 4, p = tabela + cor * 3;
                    tela[o] = b[p]; tela[o + 1] = b[p + 1]; tela[o + 2] = b[p + 2]; tela[o + 3] = 255;
                }
                escritos++;
                if (++px < w) continue;
                px = 0;
                if (!entrelacado) { linha++; continue; }
                linha += passada switch { 0 => 8, 1 => 8, 2 => 4, _ => 2 };
                while (linha >= h && passada < 3) { passada++; linha = passada switch { 1 => 4, 2 => 2, _ => 1 }; }
            }
        }
    acabou:
        // o resto dos blocos deste quadro
        i += bloco;
        return PularSubblocos(b, i);
    }
}
