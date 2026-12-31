namespace Streemu.Media;

/// <summary>Um quadro H.264 completo em Annex B, com o relógio RTP dele.</summary>
readonly record struct QuadroH264(byte[] AnnexB, uint Tempo, bool Chave);

/// <summary>
/// RFC 6184, packetization-mode=1 (NAL sozinho, STAP-A e FU-A): junta os pacotes RTP, já em ordem, em quadros Annex B. Depois de uma perda (e no começo)
/// não entrega nada até o próximo quadro-chave: quadro feito sobre o que faltou aparece quebrado na tela. O remontador da própria SIPSorcery entregou
/// 5 quadros em 10 s com o Chrome (prova 045/ponte-entrada), por isso este aqui.
/// </summary>
sealed class DesempacotadorH264
{
    static readonly byte[] Inicio = [0, 0, 0, 1];
    /// <summary>Delimitador de quadro: o mpegts pede um no começo de cada quadro.</summary>
    static readonly byte[] Delimitador = [0, 0, 0, 1, 0x09, 0xF0];
    const int MaiorQuadro = 8 * 1024 * 1024;

    readonly MemoryStream _quadro = new();
    byte[]? _sps, _pps;
    uint _tempo;
    bool _quebrado, _chave, _temSps, _emFragmento, _descartouParte;

    /// <summary>Verdadeiro até chegar um quadro-chave inteiro: é o sinal para pedir um (PLI).</summary>
    public bool EsperandoChave { get; private set; } = true;
    public long Entregues { get; private set; }
    public long Descartados { get; private set; }
    public long Chaves { get; private set; }

    /// <summary>Volta a esperar um quadro-chave (quem consome recomeçou e não tem os anteriores).</summary>
    public void Recomecar() => EsperandoChave = true;

    public QuadroH264? Receber(PacoteRtp p, bool perdeuAntes)
    {
        if (perdeuAntes)
        {
            EsperandoChave = true;
            _descartouParte = _quadro.Length > 0 && _tempo == p.Tempo; // o buraco foi no meio deste quadro: o resto dele não serve
            Limpar(contar: _quadro.Length > 0);
        }
        else if (_quadro.Length > 0 && _tempo != p.Tempo) Limpar(contar: true); // o quadro anterior ficou sem o pacote final
        if (_quadro.Length == 0) _tempo = p.Tempo;
        if (_descartouParte) { if (p.Tempo == _tempo) _quebrado = true; else _descartouParte = false; }

        if (p.Dados.Length > 0) Montar(p.Dados);
        if (!p.Marca) return null;

        QuadroH264? pronto = null;
        if (_quadro.Length > 0)
        {
            if (_quebrado) { Descartados++; EsperandoChave = true; }
            else if (EsperandoChave && !(_chave && (_temSps || _sps != null && _pps != null))) Descartados++;
            else
            {
                if (_chave) { EsperandoChave = false; Chaves++; }
                Entregues++;
                pronto = new QuadroH264(Fechar(), _tempo, _chave);
            }
        }
        Limpar(contar: false);
        _descartouParte = false;
        return pronto;
    }

    byte[] Fechar()
    {
        // quadro-chave sem os parâmetros junto (perdidos, ou o encoder só manda no começo): repõe os últimos, senão quem entra agora não decodifica
        bool repor = _chave && !_temSps && _sps != null && _pps != null;
        int extra = repor ? _sps!.Length + _pps!.Length + 8 : 0;
        var saida = new byte[Delimitador.Length + extra + (int)_quadro.Length];
        int i = 0;
        void Por(byte[] b) { b.CopyTo(saida, i); i += b.Length; }
        Por(Delimitador);
        if (repor) { Por(Inicio); Por(_sps!); Por(Inicio); Por(_pps!); }
        _quadro.GetBuffer().AsSpan(0, (int)_quadro.Length).CopyTo(saida.AsSpan(i));
        return saida;
    }

    void Limpar(bool contar)
    {
        if (contar) Descartados++;
        _quadro.SetLength(0);
        _quebrado = _chave = _temSps = _emFragmento = false;
    }

    void Montar(byte[] c)
    {
        if (_quadro.Length > MaiorQuadro) { _quebrado = true; return; }
        int tipo = c[0] & 0x1F;
        if (tipo is >= 1 and <= 23) { Nal(c); return; }
        if (tipo == 24) { StapA(c); return; }
        if (tipo == 28) { FuA(c); return; }
        _quebrado = true; // STAP-B, MTAP e FU-B não existem no modo 1
    }

    void Nal(ReadOnlySpan<byte> nal)
    {
        int tipo = nal[0] & 0x1F;
        if (tipo == 9) return; // o delimitador é posto por nós, no começo
        if (tipo == 5) _chave = true;
        if (tipo == 7) { _temSps = true; _sps = nal.ToArray(); }
        if (tipo == 8) _pps = nal.ToArray();
        _quadro.Write(Inicio);
        _quadro.Write(nal);
    }

    void StapA(byte[] c)
    {
        for (int i = 1; i < c.Length;)
        {
            if (i + 2 > c.Length) { _quebrado = true; return; }
            int tamanho = (c[i] << 8) | c[i + 1];
            if (tamanho == 0 || i + 2 + tamanho > c.Length) { _quebrado = true; return; }
            Nal(c.AsSpan(i + 2, tamanho));
            i += 2 + tamanho;
        }
    }

    void FuA(byte[] c)
    {
        if (c.Length < 2) { _quebrado = true; return; }
        bool primeiro = (c[1] & 0x80) != 0, ultimo = (c[1] & 0x40) != 0;
        if (primeiro)
        {
            int tipo = c[1] & 0x1F;
            if (tipo == 5) _chave = true;
            _quadro.Write(Inicio);
            _quadro.WriteByte((byte)((c[0] & 0xE0) | tipo));
            _emFragmento = true;
        }
        else if (!_emFragmento) { _quebrado = true; return; } // o começo do NAL se perdeu
        _quadro.Write(c, 2, c.Length - 2);
        if (ultimo) _emFragmento = false;
    }
}
