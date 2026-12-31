# Componentes de terceiros

O código do Streemu para Android é GPLv3 ([LICENSE](LICENSE)). O app usa os componentes abaixo, cada um com a sua licença.

| Componente | Licença | Versão | Origem |
|---|---|---|---|
| SRT (`libsrt.so`) | MPL-2.0 | v1.5.7 | <https://github.com/Haivision/srt> |
| Mbed TLS (dentro do `libsrt.so`) | Apache-2.0 | v3.6.8 | <https://github.com/Mbed-TLS/mbedtls> |
| .NET para Android | MIT | 10 | <https://github.com/dotnet/android> |
| **SIPSorcery** e **SIPSorceryMedia.Abstractions** (WebRTC com o navegador) | BSD de 3 cláusulas **com restrição de uso adicional**: não usar para promover políticas de apartheid do Estado de Israel, nem usar, modificar ou distribuir dentro de Israel e dos Territórios Ocupados (texto completo em [`app/Licencas/SIPSorcery-LICENSE.md`](app/Licencas/SIPSorcery-LICENSE.md), que também vai dentro do APK) | 10.0.21 | <https://github.com/sipsorcery-org/sipsorcery> |
| BouncyCastle.Cryptography (criptografia da SIPSorcery) | MIT | 2.7.0 | <https://github.com/bcgit/bc-csharp> |
| Concentus (dependência da SIPSorcery) | BSD de 3 cláusulas | 2.2.2 | <https://github.com/lostromb/concentus> |
| DnsClient (dependência da SIPSorcery) | Apache 2.0 | 1.8.0 | <https://github.com/MichaCo/DnsClient.NET> |
| websocket-sharp (pacote SIPSorcery.WebSocketSharp) | MIT | 0.0.1 | <https://github.com/sipsorcery/websocket-sharp> |
| CommunityToolkit.HighPerformance e Microsoft.Extensions.Logging.Abstractions | MIT | 8.4.2 e 10.0.11 | <https://github.com/CommunityToolkit/dotnet> e <https://github.com/dotnet/runtime> |

O `libsrt.so` é compilado pelo `nativo/compilar-srt.ps1` a partir do código de origem, nas versões acima.
