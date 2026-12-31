namespace Streemu.Media;

/// <summary>
/// Transforma o relógio RTP de uma faixa (90000/s no vídeo, 48000/s no Opus) no PTS do TS (90000/s), numa linha do tempo comum às duas. Cada faixa começa
/// pela hora de chegada do primeiro pacote; quando o navegador manda os relatórios RTCP das duas (Sender Report: relógio de parede + RTP), o áudio é
/// acertado pelo relógio dele, que é o que diz o que foi capturado junto (e de novo se um relatório de som mostrar desvio grande). Sem thread própria: quem chama serializa.
/// </summary>
sealed class LinhaDoTempoRtp(int relogio)
{
    public const long Inicio = 90000;
    bool _comecou;
    uint _rtpAnterior;
    long _rtp;                       // RTP sem a volta dos 32 bits
    long _rtpBase, _ptsBase;
    (long Rtp, double Ntp)? _relatorio;

    public bool Comecou => _comecou;
    public bool TemRelatorio => _relatorio != null;

    long Estender(uint rtp) => _rtp + unchecked((int)(rtp - _rtpAnterior));

    /// <summary>PTS deste RTP. <paramref name="agoraMs"/> é o tempo desde o começo da ligação (só vale no primeiro pacote da faixa).</summary>
    public long Pts(uint rtp, long agoraMs)
    {
        if (!_comecou)
        {
            _comecou = true; _rtpAnterior = rtp; _rtp = _rtpBase = rtp;
            _ptsBase = Inicio + agoraMs * 90;
        }
        else { _rtp = Estender(rtp); _rtpAnterior = rtp; }
        return _ptsBase + (_rtp - _rtpBase) * 90000 / relogio;
    }

    /// <summary>Um Sender Report: <paramref name="ntp"/> é a hora do navegador (32 bits de segundos, 32 de fração) no instante do RTP <paramref name="rtp"/>.</summary>
    public void Relatorio(ulong ntp, uint rtp)
    {
        if (!_comecou || ntp == 0) return;
        _relatorio = (Estender(rtp), ntp / 4294967296.0);
    }

    /// <summary>
    /// Quanto o <paramref name="outra"/> tem de andar (em PTS) para ficar certo em relação a este, pelos relatórios das duas. Nulo se falta relatório,
    /// e zero se a conta for absurda (relógios que não são o mesmo).
    /// </summary>
    public long? Correcao(LinhaDoTempoRtp outra)
    {
        if (_relatorio is not { } a || outra._relatorio is not { } b) return null;
        double aqui = _ptsBase + (a.Rtp - _rtpBase) * 90000.0 / relogio;
        double la = outra._ptsBase + (b.Rtp - outra._rtpBase) * 90000.0 / outra.Relogio;
        double certo = aqui + (b.Ntp - a.Ntp) * 90000;
        long d = (long)Math.Round(certo - la);
        return Math.Abs(d) > 90000 * 5 ? 0 : d;
    }

    int Relogio => relogio;

    public void Deslocar(long pts) => _ptsBase += pts;

    public void EsquecerRelatorio() => _relatorio = null;
}
