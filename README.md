# Teleprompter Broadcast Studio (`PROMPTER_MASTER_OUT`)

Ecossistema completo de Teleprompter Profissional para Estúdio de TV com sincronização **WebSocket a 60 Hz**, renderização suave via **LERP (Linear Interpolation)** acelerada por GPU, saída **NDI (`PROMPTER_MASTER_OUT`)** e API REST nativa para **vMix**, **Bitfocus Companion** e **Elgato Stream Deck**.

---

## 1. Estrutura do Ecossistema

- [`server.js`](./server.js): Hub Central Node.js + Servidor WebSocket (tick de 60 Hz a cada `16ms`) + API REST de automação broadcast.
- [`ndi-output.js`](./ndi-output.js): Gerenciador de saída NDI com identificador `PROMPTER_MASTER_OUT` (suporte híbrido ao binding nativo `grandiose` + GPU Web Bridge).
- [`public/operator.html`](./public/operator.html): **Master Cockpit do Operador** com gestão de escaleta/laudas, cálculo de ritmo de leitura (WPM e tempo restante), editor em tempo real, monitor de retorno espelhado e suporte a periféricos físicos (Teclado, Mouse Jog Wheel e Gamepad/Shuttle via Web Gamepad API).
- [`public/prompter.html`](./public/prompter.html): **Prompter View (Worker)** com aceleração gráfica `translate3d`, interpolação LERP a 60 FPS constantes, flip óptico (`scaleX(-1)`, `scaleY(-1)`) e modo transparente Alpha Key (`?alpha=1&clean=1`).

---

## 2. Como Executar

Na pasta do projeto (`c:\Users\ÁUDIO TV\Desktop\PROJETO TP`):

```powershell
npm install
npm start
```

Acesse:
- **Painel do Operador (Master Cockpit):** `http://localhost:3000/operator.html`
- **Tela de Exibição (Prompter View):** `http://localhost:3000/prompter.html`
- **Saída Limpa para NDI / vMix Alpha Overlay:** `http://localhost:3000/prompter.html?clean=1&alpha=1`

---

## 3. Integração com Bitfocus Companion / Stream Deck (HTTP REST)

Configure o módulo **Generic HTTP Requests** no Bitfocus Companion apontando para `http://<IP-DO-SERVIDOR>:3000`:

| Função no Stream Deck | Método | Endpoint | Body JSON |
| :--- | :---: | :--- | :--- |
| **Play / Pause** | `POST` | `/api/transport/play-pause` | `{}` |
| **Aumentar Velocidade (+0.2x)** | `POST` | `/api/transport/speed` | `{"delta": 0.2}` |
| **Reduzir Velocidade (-0.2x)** | `POST` | `/api/transport/speed` | `{"delta": -0.2}` |
| **Velocidade Fixa (1.5x)** | `POST` | `/api/transport/speed` | `{"value": 1.5}` |
| **Voltar ao Topo da Lauda** | `POST` | `/api/transport/jump` | `{"target": "top"}` |
| **Próxima Matéria da Escaleta** | `POST` | `/api/transport/jump` | `{"target": "next"}` |
| **Matéria Anterior** | `POST` | `/api/transport/jump` | `{"target": "prev"}` |
| **Inverter Espelho Horizontal** | `POST` | `/api/config/flip` | `{"axis": "horizontal"}` |
| **Inverter Espelho Vertical** | `POST` | `/api/config/flip` | `{"axis": "vertical"}` |
| **Status / Tally Feedback** | `GET` | `/api/status` | — |

---

## 4. Integração Nativa com vMix e NDI (`PROMPTER_MASTER_OUT`)

### Opção A: Captura NDI na Rede Local (`PROMPTER_MASTER_OUT`)
1. Caso possua o NewTek/Vizrt NDI Runtime e o pacote opcional `grandiose` instalado, o servidor anuncia automaticamente a fonte `PROMPTER_MASTER_OUT`.
2. Para captura **Zero-Copy GPU** em 60 FPS com canal Alpha, utilize o **NDI Screen Capture / Scan Converter** na máquina do prompter ou adicione uma entrada **Web Browser** diretamente no vMix apontando para:
   ```text
   http://<IP-DO-SERVIDOR>:3000/prompter.html?clean=1&alpha=1
   ```
   Em resolução `1920x1080` a `60 fps` — o fundo já é 100% transparente para sobreposição sobre a câmera de retorno do apresentador.

### Opção B: Script de Automação no vMix (Gatilho `OnTransitionIn`)
Para disparar o Play do Teleprompter automaticamente quando a câmera do apresentador entrar no PGM do vMix, crie um Script VB.NET no vMix:

```vbnet
Dim client As New System.Net.WebClient()
client.Headers.Add("Content-Type", "application/json")
client.UploadString("http://127.0.0.1:3000/api/transport/play-pause", "POST", "{""isPaused"": false}")
```
