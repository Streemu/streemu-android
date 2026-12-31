namespace Streemu.Media;

enum PonteSaidaMidia { Video, Audio }

/// <summary>Um PES completo do TS: um quadro H.264 (Annex B) ou um grupo de pacotes Opus.</summary>
readonly record struct PonteSaidaQuadro(PonteSaidaMidia Midia, long Pts90k, byte[] Dados);

/// <summary>
/// Demux mínimo do mpegts que o envio já produz (H.264 + Opus), para a ponte do navegador (spec 045, B6): acha os fluxos pela PMT e entrega cada PES.
/// O vídeo sai com PES de tamanho 0: o quadro só termina quando o próximo começa (+1 quadro de espera, medido na prova T4).
/// Ex.: <c>new PonteSaidaTs(q => Enviar(q)).Alimentar(bytesDoTs)</c>.
/// </summary>
sealed class PonteSaidaTs(Action<PonteSaidaQuadro> entregar)
{
    const int Pacote = 188;
    readonly byte[] _resto = new byte[Pacote];
    readonly Dictionary<int, MemoryStream> _abertos = new();
    readonly Dictionary<int, PonteSaidaMidia> _midias = new();
    readonly Dictionary<int, int> _contadores = new(); // continuity_counter do último pacote de cada fluxo
    int _restoTamanho, _pmtPid = -1;

    public void Alimentar(ReadOnlySpan<byte> pedaco)
    {
        while (pedaco.Length > 0)
        {
            if (_restoTamanho == 0 && pedaco[0] != 0x47) { pedaco = pedaco[1..]; continue; } // realinha como o TsSplitter
            int n = Math.Min(Pacote - _restoTamanho, pedaco.Length);
            pedaco[..n].CopyTo(_resto.AsSpan(_restoTamanho));
            _restoTamanho += n;
            pedaco = pedaco[n..];
            if (_restoTamanho < Pacote) return;
            _restoTamanho = 0;
            Tratar(_resto);
        }
    }

    void Tratar(byte[] p)
    {
        int pid = ((p[1] & 0x1F) << 8) | p[2];
        int adaptacao = (p[3] >> 4) & 3;
        int pos = 4 + ((adaptacao & 2) != 0 ? 1 + p[4] : 0);
        if ((adaptacao & 1) == 0 || pos >= Pacote) return;
        if (pid == 0) TratarPat(p, pos);
        else if (pid == _pmtPid) TratarPmt(p, pos);
        else if (_midias.ContainsKey(pid)) { DescartarSeFaltou(pid, p[3] & 0x0F); TratarPes(pid, (p[1] & 0x40) != 0, p.AsSpan(pos)); }
    }

    // O TsPipe joga pacotes fora (pausa do vídeo, rede travada, captura reaberta). O PES que estava aberto ficou pela metade: entregá-lo mandaria um
    // quadro cortado ao navegador logo antes do quadro-chave da retomada.
    void DescartarSeFaltou(int pid, int contador)
    {
        if (_contadores.TryGetValue(pid, out int anterior) && contador != ((anterior + 1) & 0x0F)) _abertos.Remove(pid);
        _contadores[pid] = contador;
    }

    void TratarPat(byte[] p, int pos)
    {
        int s = pos + 1 + p[pos]; // pointer_field
        if (s + 12 <= Pacote) _pmtPid = ((p[s + 10] & 0x1F) << 8) | p[s + 11];
    }

    void TratarPmt(byte[] p, int pos)
    {
        int s = pos + 1 + p[pos];
        if (s + 12 > Pacote) return;
        int fim = Math.Min(s + 3 + (((p[s + 1] & 0x0F) << 8) | p[s + 2]) - 4, Pacote);
        int i = s + 12 + (((p[s + 10] & 0x0F) << 8) | p[s + 11]);
        for (; i + 5 <= fim; i += 5 + (((p[i + 3] & 0x0F) << 8) | p[i + 4]))
        {
            int pid = ((p[i + 1] & 0x1F) << 8) | p[i + 2];
            if (p[i] == 0x1B) _midias[pid] = PonteSaidaMidia.Video;
            else if (p[i] is 0x06 or 0x0F) _midias[pid] = PonteSaidaMidia.Audio; // o Opus vai como "private data" (0x06)
        }
    }

    void TratarPes(int pid, bool inicio, ReadOnlySpan<byte> carga)
    {
        if (inicio) { Fechar(pid); _abertos[pid] = new MemoryStream(); }
        if (_abertos.TryGetValue(pid, out var pes)) pes.Write(carga);
    }

    void Fechar(int pid)
    {
        if (!_abertos.Remove(pid, out var pes) || pes.Length < 14) return;
        var d = pes.GetBuffer().AsSpan(0, (int)pes.Length);
        if (d[0] != 0 || d[1] != 0 || d[2] != 1 || (d[7] & 0x80) == 0 || 9 + d[8] >= d.Length) return;
        entregar(new PonteSaidaQuadro(_midias[pid], LerPts(d.Slice(9, 5)), d[(9 + d[8])..].ToArray()));
    }

    static long LerPts(ReadOnlySpan<byte> b) =>
        ((long)(b[0] & 0x0E) << 29) | ((long)b[1] << 22) | ((long)(b[2] & 0xFE) << 14) | ((long)b[3] << 7) | ((long)b[4] >> 1);

    /// <summary>Separa os pacotes Opus de um PES (cabeçalho de controle do Opus em TS: 0x7F 0xE0 e o tamanho em bytes 0xFF).</summary>
    public static IEnumerable<byte[]> PacotesOpus(byte[] pes)
    {
        int i = 0;
        while (i + 3 <= pes.Length && pes[i] == 0x7F && (pes[i + 1] & 0xE0) == 0xE0)
        {
            int flags = pes[i + 1], tamanho = 0;
            for (i += 2; i < pes.Length;) { int b = pes[i++]; tamanho += b; if (b != 0xFF) break; }
            if ((flags & 0x10) != 0) i += 2;
            if ((flags & 0x08) != 0) i += 2;
            if ((flags & 0x04) != 0 && i < pes.Length) i += 1 + pes[i];
            if (tamanho <= 0 || i + tamanho > pes.Length) yield break;
            yield return pes.AsSpan(i, tamanho).ToArray();
            i += tamanho;
        }
    }
}
