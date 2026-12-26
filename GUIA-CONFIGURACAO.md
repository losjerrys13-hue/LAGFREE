# LAGFREE — Aplicativo Próprio (Estilo ExitLag, 100% Gratuito e Open-Source)

Tudo foi configurado automaticamente na pasta de instalação do LAGFREE (ex.: `C:\Program Files\LAGFREE`).

## Como Usar (Recomendado: Aplicativo `LAGFREE.exe`)

1. Abra **`LAGFREE.exe`** (ou o atalho **LAGFREE** na Área de Trabalho) e aceite o UAC.
2. Na primeira abertura, clique no botão laranja no topo: **`Instalar WireGuard (1 clique)`** (se ainda não estiver instalado).
3. Escolha qualquer jogo na barra lateral esquerda (ou clique em **`+ Adicionar Jogo`** / **`Escanear`**).
   - **ARC Raiders** já vem pré-configurado com **`warp-arc-raiders-NA.conf`** (Virgínia NA, dual-stack IPv4+IPv6, auto-ativar ligado).
4. **Somente no Jogo — isolado por processo (ativado por padrão):**
   - Com **`Somente no Jogo (isolado)`** marcado na barra lateral, o LAGFREE usa o motor **`mihomo.exe` + `wintun.dll` assinado (`WireGuard LLC`)** com regras `PROCESS-NAME` + `MATCH,DIRECT`.
   - **Apenas o `.exe` do jogo passa pelo túnel WARP.** Windows, Chrome, Edge, Discord, Steam e downloads continuam **100% na sua internet direta (`warp=off`)**, com DNS local intacto e **zero hooks no processo do jogo**.
   - Quando a **`Auto-Rota na Partida`** detecta troca de servidor/região, o LAGFREE troca o endpoint do jogo **instantaneamente via API local (0 ms, sem reiniciar o adaptador)**.
   - Se desmarcar `Somente no Jogo (isolado)`, volta ao modo WireGuard tradicional usando o arquivo `.conf` selecionado.
5. **Auto-Rota na Partida (ativada por padrão):**
   - Com o jogo aberto e o app como Administrador, o LAGFREE detecta o IP/porta real da partida via `Microsoft-Windows-Kernel-Network` (ETW read-only, UDP/TCP) + tabelas nativas (`iphlpapi.dll`), identifica a região via GeoIP com cache e seleciona o melhor endpoint — ou mantém **Direto ISP** quando a rota direta for melhor (ex.: Brasil SP).
   - Use **`Calibrar Auto`** para atualizar o cache de rotas das 8 regiões contra os 21 endpoints WARP + servidores customizados (`configs\route-cache.json`, TTL de 60 min).
   - Use **`Servidores (21)`** para importar arquivos WireGuard `.conf` externos (ProtonVPN, Oracle Cloud VPS, Mullvad ou VPN própria).
   - Use o botão **`vX.Y.Z • Verificar Update (OTA)`** na barra lateral para baixar e aplicar novas versões diretamente do GitHub Releases com verificação SHA-256.
5. Clique em **`ATIVAR OTIMIZAÇÃO`** — ou deixe o **`Monitor automático`** ligado para ativar/desativar sozinho ao abrir/fechar o jogo.
6. Clique em **`HUD In-Game`** para ver **ping, jitter, perda, status `AUTO PARTIDA` / `LOBBY` e gráfico em tempo real** por cima do jogo (marque **`Click-Through`** para os cliques atravessarem o HUD).
7. Use **`Testar OFF vs ON`** e **`Otimizar Rota`** dentro do próprio app para comparar e atualizar a melhor rota.
8. **Diagnóstico e testes:** erros inesperados são gravados em `configs\lagfree-error.log`; para validar toda a saúde do app, execute `LAGFREE.exe --smoke-test` (gera `configs\_smoke_result.txt`).

*Para recompilar o executável após alterações em `app\*.cs`, execute `build.ps1` (compila com `/warn:4`).*

---

## Estrutura de Pastas e Arquivos

- `Netch\Netch.App.exe` — Cliente open-source **Netch 2.2.0** (GPLv3, com `mihomo`, `WinTun` e `NetFilter` embutidos). SHA256 verificado contra a release oficial.
- `Iniciar-Netch-Admin.bat` — Atalho para abrir o Netch como Administrador (obrigatório para criar o roteamento de jogos).
- `wgcf\wgcf.exe` — Utilitário oficial **wgcf v2.3.1** (usado para registrar a conta gratuita da Cloudflare WARP e gerar as chaves WireGuard).
- `wgcf\wgcf-account.toml` — Dados da sua conta gratuita WARP (**não compartilhe este arquivo**).
- `wgcf\wgcf-profile.conf` — Perfil WireGuard original gerado pelo `wgcf`.
- `configs\warp-gaming-ipv4-otimizado.conf` — **RECOMENDADO (Geral / Europa)**: endpoint `188.114.98.1:2408` (validado em rota real: **-75 ms na Europa**, **6,4 ms em SP**), `MTU = 1280` e `PersistentKeepalive = 25`.
- `configs\warp-gaming-eua.conf` — **Otimizado para EUA Leste / Virgínia**: endpoint `188.114.97.1:2408` (~122 ms nos EUA, ~145 ms na Europa, ~8 ms em SP).
- `configs\warp-arc-raiders-NA.conf` — **ARC Raiders NA (Recomendado, Completo)**: endpoint `188.114.96.1:2408` (**122 ms / jitter 0,4 ms em Virgínia** vs 141,7 ms / jitter 9,3 ms direto).
- `configs\warp-arc-na-split.conf` — **ARC Raiders NA (Split-Tunneling Nativo WireGuard)**: mesmo endpoint `188.114.96.1:2408`, roteando **apenas os 247 blocos oficiais AWS EC2 `us-east-1` (Virgínia)** pelo WARP; Discord, navegador, Steam e jogos BR ficam 100% diretos, sem hooks de processo (seguro com EAC/Elytra).
- `Netch\mode\Game\ARC Raiders (NA).json` — Modo pronto para o Netch (`PioneerGame.exe`), caso queira usar fora do WireGuard oficial (prefira WireGuard oficial por causa do anti-cheat EAC/Elytra).
- `configs\warp-gaming-dualstack.conf` — Versão com IPv4 + IPv6 (`188.114.98.1:2408`).
- `configs\warp-gaming-anycast-fallback.conf` — Fallback usando `engage.cloudflareclient.com:2408`.
- `configs\ultimo-benchmark.csv` — Resultado do último teste ICMP dos endpoints.
- `downloads\wireguard-installer.exe` — Instalador oficial do **WireGuard para Windows** (assinatura verificada `WireGuard LLC`), ideal para jogos com anti-cheat em nível de kernel.
- `otimizar-endpoints.ps1` / `Testar-e-Otimizar.bat` — Testa ICMP nos 17 endpoints Cloudflare WARP e atualiza seus `.conf` (atenção: menor ping ICMP nem sempre significa melhor rota internacional).
- `Testar-Rotas-Reais.ps1` / `Testar-Rotas-Reais.bat` — **Testa o túnel WireGuard ao vivo** (sem precisar de Admin e sem alterar sua internet) comparando latência real **Direto vs WARP** para São Paulo, EUA Leste e Europa.

---

## Como Usar (Passo a Passo)

### Opção 1: Netch 2.2.0 (Roteamento só no jogo — estilo ExitLag)

1. Execute **`Iniciar-Netch-Admin.bat`** (aceite o aviso do Windows/UAC).
2. **Importar o perfil WARP WireGuard:**
   - Vá na aba **Nodes / Nós** (ou **Servers**).
   - Clique em **Import / Importar** → **Import from file / Importar arquivo** (ou **Clipboard**).
   - Selecione o arquivo:
     `<pasta-do-LAGFREE>\configs\warp-gaming-ipv4-otimizado.conf`
   - Selecione o nó importado.
   - *(Opcional)* Clique em **Testar Latência** para confirmar a resposta do túnel.
3. **Escolher o Modo (qual jogo acelerar):**
   - Na tela principal, em **Mode / Modo**:
     - Para jogos da Steam: escolha **`Steam Games`** (ou `Steam Games (with Steam)`).
     - Para jogos específicos já listados (CS2, LoL, GTA V, Minecraft, EA, Battlenet, Rockstar, etc.): pesquise na lista em `Game` ou `TUNTAP`.
     - **Para qualquer outro jogo:** vá em **Mode → Create Process Mode** (ou editar modo), escolha a pasta onde está o `.exe` do jogo (ex.: `C:\Jogos\MeuJogo\`) ou adicione o nome do executável (ex.: `meu_jogo.exe`).
     - **Dica:** Para jogos com anti-cheat agressivo (Valorant/Vanguard, FACEIT, EAC, BattlEye), prefira um modo **TUNTAP (`TunMode`)** ou a **Opção 2** abaixo.
4. Clique em **Start / Iniciar**.
5. Abra o jogo **depois** que o Netch já estiver conectado.

### Opção 2: Cliente Oficial WireGuard (Mais compatível com Anti-Cheats)

Recomendado para seus jogos com anti-cheat em nível de kernel (**PUBG / BattlEye**, **Delta Force / ACE**, **Marvel Rivals**, **CS2 no FACEIT**, Valorant, Fortnite, Warzone):
1. Instale `<pasta-do-LAGFREE>\downloads\wireguard-installer.exe`.
2. Abra o **WireGuard** → clique em **Importar túnel(is) de arquivo** (`Ctrl+O`).
3. Escolha `<pasta-do-LAGFREE>\configs\warp-gaming-ipv4-otimizado.conf` (ou `warp-gaming-eua.conf` se jogar em servidores da América do Norte).
4. Clique em **Ativar** antes de abrir o jogo (e **Desativar** quando terminar de jogar, se quiser voltar ao normal).

### Como Re-otimizar o Endpoint

Se algum dia o ping subir ou seu provedor mudar a rota:
- Dê duplo clique em **`Testar-e-Otimizar.bat`**.
- Ele testa os 17 endpoints da Cloudflare, mostra ping médio, jitter e perda, e atualiza os arquivos em `configs\`.
- Depois basta re-importar o `warp-gaming-ipv4-otimizado.conf` no Netch ou WireGuard.

---

## Como Verificar se Está Funcionando

Com o túnel ativo (em `Global` no Netch ou `Ativar` no WireGuard), abra no navegador ou terminal:
- `https://1.1.1.1/cdn-cgi/trace`
- Deve aparecer **`warp=on`** e **`colo=GRU`** (São Paulo).

---

## Segurança e Privacidade

- **Nunca compartilhe** `wgcf-account.toml` nem os arquivos `.conf` — eles contêm sua chave privada exclusiva da Cloudflare WARP.
- Se quiser trocar a porta `2408` por fallback (`500`, `1701` ou `4500`), execute:
  ```powershell
  powershell -ExecutionPolicy Bypass -File "<pasta-do-LAGFREE>\otimizar-endpoints.ps1" -Port 500
  ```
