// Runs in the page's own JavaScript world (manifest "world": "MAIN").
// Tells content.js about media that starts playing where it can't find it by itself:
// elements inside shadow DOM, and `new Audio()` players that are never added to the page.
(function () {
  'use strict';
  const proto = window.HTMLMediaElement && HTMLMediaElement.prototype;
  if (!proto || proto.play.__mm) return;
  const play = proto.play;
  const hooked = function () {
    try {
      if (this.isConnected) {
        // Composed + bubbling, so it reaches the document from inside shadow roots;
        // content.js reads the element from the event path.
        this.dispatchEvent(new CustomEvent('__mm_play', { bubbles: true, composed: true }));
      } else {
        // Detached: no event path to the document, so send what the downloader needs.
        window.dispatchEvent(new CustomEvent('__mm_detached', {
          detail: JSON.stringify({ src: this.currentSrc || this.src || '', video: this instanceof HTMLVideoElement }),
        }));
      }
    } catch { /* never break the page's player */ }
    return play.apply(this, arguments);
  };
  hooked.__mm = true;
  proto.play = hooked;
})();
