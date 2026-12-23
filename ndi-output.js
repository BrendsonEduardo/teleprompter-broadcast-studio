/**
 * Módulo de Saída NDI (Network Device Interface)
 * Identificador de Broadcast: PROMPTER_MASTER_OUT
 *
 * Suporta operação híbrida:
 * 1. Nativa (via bindings `grandiose` + NDI Runtime SDK) enviando quadros BGRA/UYVY 1080p60.
 * 2. Bridge GPU Zero-Copy (via NDI Screen Capture / Scan Converter ou vMix Web Browser Input com Alpha).
 */

class NDIOutputManager {
  constructor(options = {}) {
    this.sourceName = options.sourceName || 'PROMPTER_MASTER_OUT';
    this.width = options.width || 1920;
    this.height = options.height || 1080;
    this.fpsN = options.fpsN || 60000;
    this.fpsD = options.fpsD || 1000;
    this.grandiose = null;
    this.sender = null;
    this.active = false;
    this.mode = 'bridge'; // 'native-grandiose' | 'bridge'
    this.framesSent = 0;
    this.lastError = null;

    this._initBindings();
  }

  async _initBindings() {
    try {
      // Tenta carregar o binding nativo NDI (grandiose) caso instalado na máquina de broadcast
      this.grandiose = require('grandiose');
      if (this.grandiose && typeof this.grandiose.send === 'function') {
        this.sender = await this.grandiose.send({
          name: this.sourceName,
          clockVideo: true,
          clockAudio: false
        });
        this.mode = 'native-grandiose';
        this.active = true;
        console.log(`[NDI OUT] Fonte NDI nativa inicializada: "${this.sourceName}" (${this.width}x${this.height} @ 60fps)`);
      }
    } catch (err) {
      this.mode = 'bridge';
      this.active = true;
      this.lastError = 'Binding nativo grandiose não detectado; operando em modo GPU Web Bridge / NDI Scan Converter.';
      console.log(`[NDI OUT] "${this.sourceName}" pronto em modo GPU Web Bridge (/prompter.html?ndi=1)`);
    }
  }

  /**
   * Envia um buffer de vídeo bruto (BGRA / RGBA) para o barramento NDI quando o modo nativo está ativo
   * @param {Buffer} rawBuffer Buffer de pixels (width * height * 4 bytes)
   */
  sendFrame(rawBuffer) {
    if (!this.active) return false;
    this.framesSent++;

    if (this.mode === 'native-grandiose' && this.sender && rawBuffer) {
      try {
        this.sender.video({
          xres: this.width,
          yres: this.height,
          frameRateN: this.fpsN,
          frameRateD: this.fpsD,
          pictureAspectRatio: 16 / 9,
          frameFormatType: this.grandiose.FORMAT_TYPE_PROGRESSIVE || 1,
          fourCC: this.grandiose.FOURCC_BGRA || 0x41524742,
          lineStrideBytes: this.width * 4,
          data: rawBuffer
        });
        return true;
      } catch (err) {
        this.lastError = err.message;
        return false;
      }
    }
    return true;
  }

  toggle(enable) {
    this.active = typeof enable === 'boolean' ? enable : !this.active;
    return this.getStatus();
  }

  getStatus() {
    return {
      sourceName: this.sourceName,
      active: this.active,
      mode: this.mode,
      resolution: `${this.width}x${this.height}`,
      fps: Math.round(this.fpsN / this.fpsD),
      framesSent: this.framesSent,
      info: this.lastError
    };
  }
}

module.exports = { NDIOutputManager };
