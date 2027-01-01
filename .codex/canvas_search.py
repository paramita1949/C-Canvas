"""Canvas-only read-only MCP: Python 3.12, mcp, csharp-ls and CodeGraph."""
import asyncio as aio
import json
import os
import sys
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Literal
from mcp.server.fastmcp import FastMCP

ROOT = Path(__file__).resolve().parents[1]
CG = Path(os.environ['LOCALAPPDATA']) / 'codegraph/current'
CSHARP_LS = Path(os.environ['LOCALAPPDATA']) / 'CanvasSearch/csharp-ls.exe'
lock = aio.Lock()
server = None
seq = 0


async def stop():
    global server
    p, server = server, None
    if p and p.returncode is None:
        p.kill()
        await p.wait()


@asynccontextmanager
async def session(_):
    try:
        yield {}
    finally:
        await stop()


mcp = FastMCP('canvas_search', lifespan=session)


async def send(**msg):
    body = json.dumps(dict(jsonrpc='2.0', **msg)).encode()
    server.stdin.write(f'Content-Length: {len(body)}\r\n\r\n'.encode() + body)
    await server.stdin.drain()


async def request(method, **params):
    global seq
    seq += 1
    await send(id=seq, method=method, params=params)
    while True:
        headers = await server.stdout.readuntil(b'\r\n\r\n')
        size = next(int(h.split(b':')[1]) for h in headers.lower().splitlines()
                    if h.startswith(b'content-length:'))
        msg = json.loads(await server.stdout.readexactly(size))
        if 'id' not in msg:
            continue
        if 'method' in msg:
            items = msg.get('params', {}).get('items', [])
            await send(id=msg['id'], result=[None]*len(items) if items else None)
        elif msg['id'] == seq:
            if 'error' in msg:
                raise RuntimeError(msg['error'])
            return msg.get('result')


@mcp.tool()
async def roslyn(action: Literal['definition','references','implementation','typeDefinition','hover','documentSymbol'],
                 file: str, line: int = 1, column: int = 1) -> str:
    """Canvas C# semantic lookup. One-based line and UTF-16 column inside identifier."""
    global server
    path = (ROOT / file).resolve()
    if not path.is_relative_to(ROOT) or path.suffix.lower() != '.cs' or min(line,column)<1:
        raise ValueError('Expected project .cs file and positive coordinates')
    async with lock:
        try:
            async with aio.timeout(45):
                if server is None or server.returncode is not None:
                    server = await aio.create_subprocess_exec(CSHARP_LS, 'server', '--stdio', '-s', 'ImageColorChanger.sln',
                        '-l','warning', cwd=ROOT, stdin=aio.subprocess.PIPE, stdout=aio.subprocess.PIPE)
                    await request('initialize', processId=os.getpid(), rootUri=ROOT.as_uri(), capabilities={})
                    await send(method='initialized', params={})
                doc = dict(uri=path.as_uri())
                await send(method='textDocument/didOpen', params=dict(textDocument=dict(**doc,
                    languageId='csharp',version=1,text=path.read_text(encoding='utf-8-sig'))))
                args = dict(textDocument=doc)
                if action != 'documentSymbol':
                    args['position'] = dict(line=line-1, character=column-1)
                if action == 'references':
                    args['context'] = dict(includeDeclaration=True)
                result = await request('textDocument/'+action, **args)
                await send(method='textDocument/didClose', params=dict(textDocument=doc))
                return json.dumps(result,ensure_ascii=False)
        except BaseException:
            await stop()
            raise


@mcp.tool()
async def graph(action: Literal['query','callers','callees','impact'], symbol: str) -> str:
    """Bounded CodeGraph lookup. 5s for query; 15s for call chains and impact."""
    if not symbol.strip() or symbol.startswith('-'):
        raise ValueError('Expected symbol')
    seconds = 5 if action == 'query' else 15
    p = await aio.create_subprocess_exec(CG/'node.exe','--liftoff-only','--disable-warning=ExperimentalWarning',
        CG/'lib/dist/bin/codegraph.js',action,symbol,cwd=ROOT,stdout=aio.subprocess.PIPE,stderr=aio.subprocess.STDOUT)
    try:
        output,_ = await aio.wait_for(p.communicate(),seconds)
        return f'exit={p.returncode}\n'+output.decode(errors='replace')
    except TimeoutError:
        return f'Timeout after {seconds}s; use rg or roslyn instead.'
    finally:
        if p.returncode is None:
            p.kill()
            await p.wait()


if __name__ == '__main__':
    if len(sys.argv)==1:
        mcp.run()
    else:
        sys.stdout.reconfigure(encoding='utf-8')
        async def cli():
            async with session(None):
                if sys.argv[1]=='graph':
                    print(await graph(*sys.argv[2:]))
                elif sys.argv[1]=='roslyn':
                    print(await roslyn(*sys.argv[2:4], *map(int,sys.argv[4:])))
                else:
                    raise SystemExit('Use graph ACTION SYMBOL or roslyn ACTION FILE [LINE COLUMN]')
        aio.run(cli())
