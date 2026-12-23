/* Carries JSON messages to and from the engine: through WebView2 in the app, through a socket in the simulator. */
export function connect(receive) {
  const host = window.chrome?.webview;
  if (host) {
    host.addEventListener('message', e => receive(e.data));
    return { send: message => host.postMessage(message) };
  }
  const socket = new WebSocket(`ws://${location.host}/engine${location.search}`), waiting = [];
  socket.addEventListener('message', e => receive(JSON.parse(e.data)));
  socket.addEventListener('open', () => waiting.splice(0).forEach(m => socket.send(m)));
  return { send: message => { const m = JSON.stringify(message); socket.readyState === WebSocket.OPEN ? socket.send(m) : waiting.push(m); } };
}
