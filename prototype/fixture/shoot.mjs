import { chromium } from 'playwright-core'; import fs from 'fs'; import path from 'path'; import { pathToFileURL } from 'url';
const out = process.argv[2]; const b = await chromium.launch({ channel: process.env.CH || 'msedge' });
for (const [name, w, h, k, d] of [['z100', 1920, 1080, 1, ''], ['z125', 1536, 864, 1.25, ''], ['z150', 1280, 720, 1.5, ''], ['z200uhd', 1920, 1080, 2, ''], ['dark150', 1280, 720, 1.5, '1'], ['list', 1716, 960, 2.237, 'L']]) {
  const dir = path.join(out, name); fs.mkdirSync(dir, { recursive: true });
  const pg = await (await b.newContext({ viewport: { width: w, height: h }, deviceScaleFactor: k })).newPage();
  const list = d === 'L';
  const shots = list ? [['r1', 'a'], ['p1', 'a'], ['p2', 'b']] : [['r1', 'closed'], ['r2', 'open'], ['n1', 'chosen'], ['n2', 'toast'], ['p1', 'closed'], ['p2', 'open'], ['p3', 'scroll'], ['p4', 'chosen'], ['p5', 'toast'], ['p6', 'closed']];
  for (const [f, s] of shots) {
    await pg.goto(pathToFileURL(path.resolve(list ? 'list.html' : 'flow.html')) + `?s=${s}&d=${d}`);
    await pg.screenshot({ path: path.join(dir, f + '.png') });
    // 重なりの下に隠れた文字は対象から外す
    const items = await pg.evaluate(k => [...document.querySelectorAll('.p,.s')].flatMap(e => [...e.getClientRects()].map((r, n) => {
      const vis = [0.1, 0.5, 0.9].some(t => { const x = document.elementFromPoint(r.x + r.width * t, r.y + r.height / 2); return x === e; });
      return vis ? { text: e.textContent + (n ? `(${n + 1}行目)` : ''), x: r.x * k, y: r.y * k, w: r.width * k, h: r.height * k, secret: e.className === 's' } : null;
    })).filter(Boolean), k);
    fs.writeFileSync(path.join(dir, f + '.json'), JSON.stringify(items));
  }
}
await b.close();
