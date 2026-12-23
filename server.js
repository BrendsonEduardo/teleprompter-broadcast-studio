const http = require('http');
const path = require('path');
const fs = require('fs');
const crypto = require('crypto');
const os = require('os');
const { NDIOutputManager } = require('./ndi-output');

const PORT = process.env.PORT || 3000;

// Inicializa o módulo de saída NDI com identificador de broadcast PROMPTER_MASTER_OUT
const ndiManager = new NDIOutputManager({
  sourceName: 'PROMPTER_MASTER_OUT',
  width: 1920,
  height: 1080
});

// Escaleta padrão de telejornalismo (Rundown / Laudas)
const rundownStories = [
  {
    id: 'bloco-01-materia-01',
    retranca: 'ABERTURA / ESCALADA',
    bloco: 'BLOCO 01',
    cam: 'CAM 1',
    text: `[BOA NOITE]\n\nBEM-VINDOS AO JORNAL DA REDE.\n\n[CORTA CÂMERA 1]\n\nHOJE VAMOS ACOMPANHAR AS PRINCIPAIS NOTÍCIAS DO DIA E OS DESDOBRAMENTOS POLÍTICOS E ECONÔMICOS NO PAÍS.\n\n[CORTA GC - MANCHETE PRINCIPAL]\n\nMAIS DETALHES EM INSTANTES APÓS O INTERVALO COMERCIAL.`
  },
  {
    id: 'bloco-01-materia-02',
    retranca: 'ECONOMIA - TAXA DE JUROS',
    bloco: 'BLOCO 01',
    cam: 'CAM 2',
    text: `[CORTA CÂMERA 2]\n\nO COMITÊ DE POLÍTICA MONETÁRIA DIVULGOU HÁ POUCO A NOVA DECISÃO SOBRE A TAXA BÁSICA DE JUROS.\n\n[ENTRA ARTE TELA CHEIA - SELIC]\n\nSEGUNDO OS ANALISTAS DO MERCADO FINANCEIRO, O CENÁRIO DE INFLAÇÃO SEGUE CONTROLADO, MAS EXIGE CAUTELA NOS PRÓXIMOS TRIMESTRES.\n\n[CHAMA VIVO - BRASÍLIA]\n\nVAMOS AO VIVO PARA BRASÍLIA COM MAIS INFORMAÇÕES DIRETO DO MINISTÉRIO DA FAZENDA.`
  },
  {
    id: 'bloco-01-materia-03',
    retranca: 'PREVISÃO DO TEMPO',
    bloco: 'BLOCO 01',
    cam: 'CAM 3',
    text: `[CORTA CÂMERA 3 - TELÃO]\n\nUMA FRENTE FRIA AVANÇA PELO SUL E SUDESTE DO PAÍS NESTA QUARTA-FEIRA, TRAZENDO CHUVAS INTENSAS E QUEDA NAS TEMPERATURAS.\n\n[ENTRA MAPA SATÉLITE]\n\nNAS CAPITAIS DO NORDESTE E CENTRO-OESTE, O SOL PREDOMINA E OS ÍNDICES DE UMIDADE RELATIVA DO AR CONTINUAM EM ALERTA.`
  },
  {
    id: 'bloco-02-materia-01',
    retranca: 'ENCERRAMENTO',
    bloco: 'BLOCO 02',
    cam: 'CAM 1',
    text: `[CORTA CÂMERA 1 - PLANO GERAL]\n\nO JORNAL DA REDE FICA POR AQUI.\n\nTODAS AS REPORTAGENS DESTA EDIÇÃO JÁ ESTÃO DISPONÍVEIS NO NOSSO PORTAL E NAS REDES SOCIAIS.\n\n[SOBE CRÉDITOS / TRILHA FINAL]\n\nUMA EXCELENTE NOITE A TODOS E ATÉ AMANHÃ.`
  }
];

// Estado centralizado do sistema
const prompterState = {
  storyId: rundownStories[0].id,
  scrollY: 0,
  speed: 1.5,
  isPaused: true,
  flipH: false,
  flipV: false,
  fontFamily: "'Segoe UI', 'Roboto', 'Helvetica Neue', Arial, sans-serif",
  fontSizePx: 58,
  marginPercent: 10,
  cueLinePercent: 38,
  alphaMode: false,
  text: rundownStories[0].text
};

let lastOperatorScrollUpdate = 0;

// ============================================================================
// SUPORTE HÍBRIDO: Express + WS (quando instalados) OU Nativo Zero-Dependency
// (Garante operação imediata mesmo em ilhas de edição/estúdios sem internet)
// ============================================================================
let expressLib = null;
let wsLib = null;
try {
  expressLib = require('express');
  wsLib = require('ws');
} catch (_) {
  // Fallback nativo RFC6455 + HTTP caso npm install ainda não tenha sido executado
}

const activeClients = new Set();

function sendWsFrame(client, str) {
  if (typeof client.send === 'function') {
    if (client.readyState === 1) client.send(str);
    return;
  }
  // Codificador RFC6455 nativo para socket TCP bruto
  if (client.destroyed || !client.writable) return;
  const payload = Buffer.from(str, 'utf8');
  const len = payload.length;
  let header;
  if (len < 126) {
    header = Buffer.alloc(2);
    header[0] = 0x81;
    header[1] = len;
  } else if (len < 65536) {
    header = Buffer.alloc(4);
    header[0] = 0x81;
    header[1] = 126;
    header.writeUInt16BE(len, 2);
  } else {
    header = Buffer.alloc(10);
    header[0] = 0x81;
    header[1] = 127;
    header.writeBigUInt64BE(BigInt(len), 2);
  }
  client.write(Buffer.concat([header, payload]));
}

// Broadcast WebSocket para todos os nós conectados
function broadcast(type, payload) {
  const message = JSON.stringify({
    type,
    timestamp: Date.now(),
    payload
  });

  activeClients.forEach((client) => {
    sendWsFrame(client, message);
  });
}

function selectStoryById(storyId, resetScroll = true) {
  const found = rundownStories.find((s) => s.id === storyId);
  if (!found) return null;
  prompterState.storyId = found.id;
  prompterState.text = found.text;
  if (resetScroll) {
    prompterState.scrollY = 0;
  }
  return found;
}

function handleIncomingWsMessage(client, rawStr) {
  try {
    const msg = JSON.parse(rawStr);
    if (msg.type === 'UPDATE_STATE') {
      if (typeof msg.payload.scrollY === 'number') {
        lastOperatorScrollUpdate = Date.now();
      }
      Object.assign(prompterState, msg.payload);
      const story = rundownStories.find((s) => s.id === prompterState.storyId);
      if (story && typeof msg.payload.text === 'string') {
        story.text = msg.payload.text;
      }
      broadcast('SYNC_STATE', prompterState);
    } else if (msg.type === 'UPDATE_CONFIG') {
      Object.assign(prompterState, msg.payload);
      const story = rundownStories.find((s) => s.id === prompterState.storyId);
      if (story && typeof msg.payload.text === 'string') {
        story.text = msg.payload.text;
      }
      broadcast('UPDATE_CONFIG', prompterState);
    } else if (msg.type === 'PROMPTER_VIEWPORT') {
      broadcast('PROMPTER_VIEWPORT', msg.payload);
    } else if (msg.type === 'PROMPTER_ACK') {
      broadcast('PROMPTER_ACK', msg.payload);
    } else if (msg.type === 'PING_CHECK') {
      sendWsFrame(
        client,
        JSON.stringify({
          type: 'PONG_CHECK',
          timestamp: Date.now(),
          clientTimestamp: msg.timestamp
        })
      );
    }
  } catch (err) {
    console.error('Erro ao processar pacote WS:', err.message);
  }
}

// Tick de sincronização a 60 Hz para alinhamento absoluto dos workers
setInterval(() => {
  if (!prompterState.isPaused && Date.now() - lastOperatorScrollUpdate > 40) {
    prompterState.scrollY = Math.max(0, Number((prompterState.scrollY + prompterState.speed).toFixed(2)));
  }

  broadcast('SYNC_STATE', {
    storyId: prompterState.storyId,
    scrollY: prompterState.scrollY,
    speed: prompterState.speed,
    isPaused: prompterState.isPaused
  });
}, 16);

// ==========================================
// HANDLERS DE ROTAS REST (vMix, Companion)
// ==========================================
function handleApiRequest(method, urlPath, body, resJson) {
  if (method === 'GET' && urlPath === '/api/status') {
    return resJson(200, {
      status: 'online',
      connectedClients: activeClients.size,
      ndi: ndiManager.getStatus(),
      state: prompterState
    });
  }

  if (method === 'POST' && urlPath === '/api/transport/play-pause') {
    if (typeof body?.isPaused === 'boolean') {
      prompterState.isPaused = body.isPaused;
    } else {
      prompterState.isPaused = !prompterState.isPaused;
    }
    broadcast('TRANSPORT_COMMAND', { action: 'SET_PAUSE', isPaused: prompterState.isPaused });
    return resJson(200, { success: true, isPaused: prompterState.isPaused });
  }

  if (method === 'POST' && urlPath === '/api/transport/speed') {
    const { delta, value } = body || {};
    if (typeof value === 'number') {
      prompterState.speed = Math.max(0, Math.min(20, Number(value.toFixed(2))));
    } else if (typeof delta === 'number') {
      prompterState.speed = Math.max(0, Math.min(20, Number((prompterState.speed + delta).toFixed(2))));
    }
    broadcast('TRANSPORT_COMMAND', { action: 'SET_SPEED', speed: prompterState.speed });
    return resJson(200, { success: true, speed: prompterState.speed });
  }

  if (method === 'POST' && urlPath === '/api/transport/jump') {
    const { target, storyId } = body || {};
    const currentIndex = rundownStories.findIndex((s) => s.id === prompterState.storyId);

    if (target === 'top') {
      prompterState.scrollY = 0;
    } else if (target === 'next') {
      const nextIndex = (currentIndex + 1) % rundownStories.length;
      selectStoryById(rundownStories[nextIndex].id, true);
      broadcast('UPDATE_CONFIG', prompterState);
    } else if (target === 'prev') {
      const prevIndex = (currentIndex - 1 + rundownStories.length) % rundownStories.length;
      selectStoryById(rundownStories[prevIndex].id, true);
      broadcast('UPDATE_CONFIG', prompterState);
    } else if (storyId) {
      selectStoryById(storyId, true);
      broadcast('UPDATE_CONFIG', prompterState);
    }

    broadcast('TRANSPORT_COMMAND', {
      action: 'JUMP',
      target: target || 'story',
      storyId: prompterState.storyId,
      scrollY: prompterState.scrollY
    });
    return resJson(200, {
      success: true,
      target,
      storyId: prompterState.storyId,
      scrollY: prompterState.scrollY
    });
  }

  if (method === 'POST' && urlPath === '/api/config/flip') {
    const { axis } = body || {};
    if (axis === 'horizontal') prompterState.flipH = !prompterState.flipH;
    if (axis === 'vertical') prompterState.flipV = !prompterState.flipV;
    broadcast('UPDATE_CONFIG', { flipH: prompterState.flipH, flipV: prompterState.flipV });
    return resJson(200, { success: true, flipH: prompterState.flipH, flipV: prompterState.flipV });
  }

  if (method === 'GET' && urlPath === '/api/rundown') {
    return resJson(200, {
      stories: rundownStories,
      activeStoryId: prompterState.storyId
    });
  }

  if (method === 'POST' && urlPath === '/api/rundown') {
    const { id, retranca, bloco, cam, text } = body || {};
    const newStory = {
      id: id || `materia-${Date.now()}`,
      retranca: (retranca || 'NOVA LAUDA').toUpperCase(),
      bloco: (bloco || 'BLOCO 01').toUpperCase(),
      cam: (cam || 'CAM 1').toUpperCase(),
      text: text || '[CORTA CÂMERA 1]\n\nDIGITE O TEXTO DA LAUDA AQUI.'
    };
    rundownStories.push(newStory);
    broadcast('RUNDOWN_UPDATED', { stories: rundownStories, activeStoryId: prompterState.storyId });
    return resJson(200, { success: true, story: newStory, stories: rundownStories });
  }

  if (method === 'PUT' && urlPath.startsWith('/api/rundown/')) {
    const id = decodeURIComponent(urlPath.replace('/api/rundown/', ''));
    const story = rundownStories.find((s) => s.id === id);
    if (!story) return resJson(404, { error: 'Lauda não encontrada' });

    const { retranca, bloco, cam, text } = body || {};
    if (typeof retranca === 'string') story.retranca = retranca;
    if (typeof bloco === 'string') story.bloco = bloco;
    if (typeof cam === 'string') story.cam = cam;
    if (typeof text === 'string') story.text = text;

    if (prompterState.storyId === story.id) {
      prompterState.text = story.text;
      broadcast('UPDATE_CONFIG', prompterState);
    }
    broadcast('RUNDOWN_UPDATED', { stories: rundownStories, activeStoryId: prompterState.storyId });
    return resJson(200, { success: true, story, stories: rundownStories });
  }

  if (method === 'DELETE' && urlPath.startsWith('/api/rundown/')) {
    const id = decodeURIComponent(urlPath.replace('/api/rundown/', ''));
    const idx = rundownStories.findIndex((s) => s.id === id);
    if (idx === -1) return resJson(404, { error: 'Lauda não encontrada' });

    rundownStories.splice(idx, 1);
    if (rundownStories.length === 0) {
      rundownStories.push({
        id: `materia-${Date.now()}`,
        retranca: 'NOVA LAUDA',
        bloco: 'BLOCO 01',
        cam: 'CAM 1',
        text: '[CORTA CÂMERA 1]\n\nDIGITE O TEXTO DA LAUDA AQUI.'
      });
    }

    if (!rundownStories.some((s) => s.id === prompterState.storyId)) {
      selectStoryById(rundownStories[0].id, true);
      broadcast('UPDATE_CONFIG', prompterState);
    }

    broadcast('RUNDOWN_UPDATED', { stories: rundownStories, activeStoryId: prompterState.storyId });
    return resJson(200, { success: true, stories: rundownStories, activeStoryId: prompterState.storyId });
  }

  if (method === 'GET' && urlPath === '/api/ndi/status') {
    return resJson(200, ndiManager.getStatus());
  }

  if (method === 'POST' && urlPath === '/api/ndi/toggle') {
    const status = ndiManager.toggle(body?.active);
    broadcast('NDI_STATUS', status);
    return resJson(200, status);
  }

  return false;
}

let server;

if (expressLib && wsLib) {
  const app = expressLib();
  server = http.createServer(app);
  const wss = new wsLib.WebSocketServer({ server });

  app.use(expressLib.json({ limit: '10mb' }));
  app.use(expressLib.static(path.join(__dirname, 'public')));

  app.get('/', (req, res) => res.redirect('/operator.html'));

  app.use((req, res, next) => {
    if (!req.path.startsWith('/api/')) return next();
    const handled = handleApiRequest(req.method, req.path, req.body, (code, data) => {
      res.status(code).json(data);
    });
    if (handled === false) next();
  });

  wss.on('connection', (ws) => {
    activeClients.add(ws);
    sendWsFrame(
      ws,
      JSON.stringify({
        type: 'INIT_STATE',
        timestamp: Date.now(),
        payload: {
          ...prompterState,
          rundown: rundownStories,
          ndi: ndiManager.getStatus()
        }
      })
    );

    ws.on('message', (data) => handleIncomingWsMessage(ws, data.toString()));
    ws.on('close', () => activeClients.delete(ws));
  });
} else {
  // Servidor HTTP + WebSocket RFC6455 nativo (Zero-Dependency Fallback)
  const publicDir = path.join(__dirname, 'public');
  const mimeTypes = {
    '.html': 'text/html; charset=utf-8',
    '.css': 'text/css; charset=utf-8',
    '.js': 'application/javascript; charset=utf-8',
    '.json': 'application/json; charset=utf-8'
  };

  server = http.createServer((req, res) => {
    const parsedUrl = new URL(req.url, `http://${req.headers.host || 'localhost'}`);
    const urlPath = parsedUrl.pathname;

    if (urlPath === '/') {
      res.writeHead(302, { Location: '/operator.html' });
      return res.end();
    }

    if (urlPath.startsWith('/api/')) {
      let rawBody = '';
      req.on('data', (chunk) => {
        rawBody += chunk;
      });
      req.on('end', () => {
        let body = {};
        try {
          if (rawBody) body = JSON.parse(rawBody);
        } catch (_) {}
        const handled = handleApiRequest(req.method, urlPath, body, (code, data) => {
          res.writeHead(code, { 'Content-Type': 'application/json; charset=utf-8' });
          res.end(JSON.stringify(data));
        });
        if (handled === false) {
          res.writeHead(404, { 'Content-Type': 'application/json' });
          res.end(JSON.stringify({ error: 'Endpoint não encontrado' }));
        }
      });
      return;
    }

    const safeFile = path.normalize(urlPath).replace(/^(\.\.[\/\\])+/, '');
    const filePath = path.join(publicDir, safeFile);
    fs.readFile(filePath, (err, content) => {
      if (err) {
        res.writeHead(404);
        return res.end('Not Found');
      }
      const ext = path.extname(filePath);
      res.writeHead(200, { 'Content-Type': mimeTypes[ext] || 'text/plain' });
      res.end(content);
    });
  });

  server.on('upgrade', (req, socket) => {
    const key = req.headers['sec-websocket-key'];
    if (!key) return socket.destroy();
    const accept = crypto
      .createHash('sha1')
      .update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11')
      .digest('base64');

    socket.write(
      'HTTP/1.1 101 Switching Protocols\r\n' +
        'Upgrade: websocket\r\n' +
        'Connection: Upgrade\r\n' +
        `Sec-WebSocket-Accept: ${accept}\r\n\r\n`
    );

    activeClients.add(socket);
    sendWsFrame(
      socket,
      JSON.stringify({
        type: 'INIT_STATE',
        timestamp: Date.now(),
        payload: {
          ...prompterState,
          rundown: rundownStories,
          ndi: ndiManager.getStatus()
        }
      })
    );

    socket.on('data', (buf) => {
      if (buf.length < 2) return;
      const opcode = buf[0] & 0x0f;
      if (opcode === 0x08) {
        activeClients.delete(socket);
        return socket.end();
      }
      const isMasked = Boolean(buf[1] & 0x80);
      let payloadLen = buf[1] & 0x7f;
      let offset = 2;
      if (payloadLen === 126) {
        payloadLen = buf.readUInt16BE(2);
        offset = 4;
      } else if (payloadLen === 127) {
        payloadLen = Number(buf.readBigUInt64BE(2));
        offset = 10;
      }
      let mask = null;
      if (isMasked) {
        mask = buf.subarray(offset, offset + 4);
        offset += 4;
      }
      const data = Buffer.alloc(payloadLen);
      for (let i = 0; i < payloadLen && offset + i < buf.length; i++) {
        data[i] = isMasked ? buf[offset + i] ^ mask[i % 4] : buf[offset + i];
      }
      handleIncomingWsMessage(socket, data.toString('utf8'));
    });

    socket.on('close', () => activeClients.delete(socket));
    socket.on('error', () => activeClients.delete(socket));
  });
}

function getLocalIPs() {
  const interfaces = os.networkInterfaces();
  const ips = [];
  for (const name of Object.keys(interfaces)) {
    for (const iface of interfaces[name]) {
      if (iface.family === 'IPv4' && !iface.internal) {
        ips.push(iface.address);
      }
    }
  }
  return ips;
}

server.listen(PORT, () => {
  const ips = getLocalIPs();
  console.log('==============================================================');
  console.log(` [MASTER SERVER] Rodando na porta ${PORT}`);
  console.log(` - Operador     : http://localhost:${PORT}/operator.html`);
  console.log(` - Prompter View: http://localhost:${PORT}/prompter.html`);
  console.log(` - NDI / Alpha  : http://localhost:${PORT}/prompter.html?clean=1&alpha=1`);
  if (ips.length > 0) {
    console.log(` - Rede Estúdio : http://${ips[0]}:${PORT}/prompter.html`);
  }
  console.log(` - Fonte NDI    : ${ndiManager.sourceName}`);
  console.log('==============================================================');
});
