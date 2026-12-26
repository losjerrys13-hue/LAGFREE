# LAGFREE — Gaming Route Optimizer (Open-Source)

Otimizador de rotas para jogos no Windows (estilo ExitLag), **100% gratuito, open-source**, seguro para anti-cheat (sem DLL injection nem hooks em processo) e com **atualização automática OTA via GitHub Releases**.

## Download para Amigos

Baixe sempre a versão mais recente aqui:
- **[Última Release — LAGFREE-Setup.exe](https://github.com/losjerrys13-hue/LAGFREE/releases/latest)**

> **Observação sobre o SmartScreen:** como é um projeto open-source sem certificado pago de assinatura de código, o Windows pode exibir *"O Windows protegeu o computador"*. Clique em **Mais informações → Executar assim mesmo**.
>
> O instalador gera automaticamente uma conta Cloudflare WARP gratuita e exclusiva para cada PC — nenhuma chave privada é compartilhada.

## Principais Recursos

- **Somente no Jogo (isolado por processo):** usa `mihomo.exe` + driver assinado `wintun.dll` (`WireGuard LLC`) com regras `PROCESS-NAME` e `MATCH,DIRECT`. Apenas o `.exe` do jogo passa pelo túnel; Windows, navegador, Discord e downloads seguem 100% diretos.
- **Auto-Rota na Partida (ETW + GeoIP):** detecta automaticamente o IP/porta real do servidor da partida usando APIs somente leitura do Windows (`Microsoft-Windows-Kernel-Network` + `iphlpapi.dll`), identifica a região (8 regiões globais: `NA-VA`, `NA-OH`, `NA-CA`, `NA-OR`, `EU-FRA`, `EU-LON`, `BR-SP`, `ASIA-JP`) e faz hot-switch **0 ms** para o melhor servidor — ou mantém **DIRETO ISP** quando o servidor direto já for mais rápido (ex.: Brasil SP).
- **21 servidores Cloudflare WARP + Servidores Customizados:** testa automaticamente 21 endpoints WARP validados (3 sub-redes e 6 portas UDP) em paralelo dentro de 1 único processo `mihomo.exe`. Pelo botão **`Servidores (21)`**, você também pode importar arquivos WireGuard `.conf` de ProtonVPN, Oracle Cloud VPS, Mullvad ou VPN própria.
- **HUD In-Game:** overlay compacto com ping, jitter, perda de pacotes, status da partida e gráfico em tempo real (com modo `Click-Through`).
- **Atualização OTA Segura (SHA-256):** o aplicativo verifica automaticamente novas releases no GitHub (`releases/latest`), baixa `LAGFREE.exe` (Fast OTA) ou `LAGFREE-Setup.exe` (fallback/full installer), valida o hash contra `SHA256SUMS.txt` e reinicia já atualizado.

## Como Compilar do Código-Fonte

Requisitos: Windows 10/11 x64 com `.NET Framework 4.x` (`csc.exe` nativo do Windows).

```powershell
# Compilar apenas LAGFREE.exe (/warn:4)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Compilar LAGFREE.exe + dist\LAGFREE-Setup.exe + dist\SHA256SUMS.txt
# (Requer os binarios de runtime em Netch\bin\, wgcf\wgcf.exe e downloads\wireguard-installer.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1
```

## Como Publicar uma Nova Atualização OTA (1 Comando)

Depois de fazer suas alterações no código:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\publish-release.ps1 -Version "1.2.0" -Notes "Descricao das melhorias"
```

O script automaticamente:
1. Atualiza a versão em `app\AutoUpdater.cs` e `installer\SetupProgram.cs`.
2. Compila `LAGFREE.exe`, `dist\LAGFREE-Setup.exe` e `dist\SHA256SUMS.txt`.
3. Executa `--smoke-test` e `--verify-package` (bloqueia publicação se qualquer teste falhar ou se houver chave privada no pacote).
4. Faz `git commit`, `git tag vX.Y.Z` e `git push`.
5. Cria a Release no GitHub com `LAGFREE.exe`, `LAGFREE-Setup.exe`, `SHA256SUMS.txt` e `LEIA-ME-AMIGOS.txt`.

> Todos os PCs com LAGFREE instalado detectarão o aviso verde **`Atualizar OTA → vX.Y.Z`** automaticamente!

## Segurança e Privacidade

- Nunca envie arquivos `.conf`, `wgcf-account.toml`, `wgcf-profile.conf`, `lagfree-config.json` ou `configs\servers\*` para o GitHub (já bloqueados no `.gitignore`).
- Os hashes de integridade de cada release ficam em `SHA256SUMS.txt`.
- Para diagnóstico local, execute `LAGFREE.exe --smoke-test` ou `LAGFREE.exe --check-update`.

## Licença

Distribuído sob a licença **MIT**. Veja [LICENSE](LICENSE).
