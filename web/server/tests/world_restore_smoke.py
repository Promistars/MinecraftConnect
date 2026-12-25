"""Isolated world-only switch using a temporary game directory and a fake keeper."""
import gzip, io, json, os, sys, tarfile, tempfile, time
from pathlib import Path
from unittest.mock import patch
import world_restore as w


class Game:
    def __init__(self):
        self.BACKUP=w.ROOT/'test-report.json'
        self.pid=123
        self.LOG=w.ROOT/'test.log'
        self.LOG.touch()
    def read(self,path):return json.loads(path.read_bytes())
    def game(self):return self.pid
    def command(self,cmd):
        if cmd=='stop':
            self.pid=None
            w.HOLD.touch()
        with self.LOG.open('a') as f:f.write(('Saved the game' if cmd=='save-all flush' else cmd)+'\n')


def test(stream,broken=False):
    with tempfile.TemporaryDirectory(dir=Path.cwd()) as tmp:
        root=Path(tmp)
        state=root/'friendsmc-state'
        state.mkdir()
        with patch.multiple(w,ROOT=root,STATE=state,WORLD=root/'world',JOB=state/'restore.json',
                            HOLD=state/'manual-stop',PENDING=state/'restore.pending'):
            k=Game()
            (root/'isolated-tests').mkdir()
            w.WORLD.mkdir()
            (w.WORLD/'level.dat').write_bytes(b'original')
            (w.WORLD/'session.lock').touch()
            (root/'ops.json').write_text('preserved')
            job=dict(step='queued',id='f'*24,created=int(time.time()),snapshot='mc-20261220T123456Z',pid=123,size=456)
            k.BACKUP.write_text(json.dumps(dict(state='ready',records=[dict(snapshot=job['snapshot'],size=456)])))
            (state/'keeper.json').write_text(json.dumps(dict(pid=123,ready=True)))
            w.PENDING.touch()
            w.JOB.write_text(json.dumps(job))
            w.claim()
            assert not w.PENDING.exists()
            base=root/'isolated-tests'
            saved=base/'web-restore-mc-20261220T123456Z-previous'
            def copy_old(path):
                path.mkdir()
                w.shutil.copytree(w.WORLD,path/'world-before')
                w.register(path)
            copy_old(saved)
            untouched=base/'web-restore-mc-20261220T123456Z-untouched'
            copy_old(untouched)
            (untouched/'retained.json').unlink()
            unsafe=base/'web-restore-mc-20261220T123456Z-unsafe'
            copy_old(unsafe)
            (unsafe/'world-before/link').symlink_to(w.WORLD)
            modified=base/'web-restore-mc-20261220T123456Z-modified'
            copy_old(modified)
            (modified/'world-before/level.dat').write_bytes(b'changed')
            def start(game):
                assert (saved/'world-before/level.dat').exists()
                if broken and (w.WORLD/'level.dat').read_bytes()!=b'original':raise RuntimeError('simulated failure')
                game.pid=124
                w.HOLD.unlink()
            with patch.object(w,'start',start),patch.object(w.time,'sleep',lambda _:None):
                try:w.apply(k,w.read(w.JOB),stream)
                except RuntimeError as e:
                    if not broken or str(e)!='simulated failure':raise
            assert w.read(w.JOB)['step']==('reverted' if broken else 'done')
            assert ((w.WORLD/'level.dat').read_bytes()==b'original')==broken
            assert saved.exists()==broken
            assert all((p/'world-before/level.dat').exists() for p in [untouched,unsafe,modified])
            new=[p for p in base.iterdir() if p not in (saved,untouched,unsafe,modified)]
            assert len(new)==1
            if not broken:
                assert (new[0]/'world-before/level.dat').read_bytes()==b'original'
                assert w.retained(new[0])==w.read(new[0]/'retained.json')
            else:
                assert not (new[0]/'retained.json').exists()
            assert (root/'ops.json').read_text()=='preserved' and k.pid==124
            assert '60 ' in k.LOG.read_text()
            print('PASS fallback' if broken else 'PASS restore + retained old world')


def sample(bad=False):
    f=io.BytesIO()
    with tarfile.open(fileobj=f,mode='w:gz') as archive:
        names=['world/level.dat','world/session.lock','world/players/data/a.dat','ops.json']
        names+=['world/dimensions/minecraft/'+n+'/region/r.0.0.mca' for n in ('overworld','the_end','the_nether')]
        if bad:names+=['world/../../evil']
        for n in names:
            entry=tarfile.TarInfo('MineCraft/'+n)
            data=gzip.compress(b'\x0ahello')
            entry.size=len(data)
            archive.addfile(entry,io.BytesIO(data))
    f.seek(0)
    return f


if __name__=='__main__':
    if sys.argv[1:]==['real-archive']:
        test(sys.stdin.buffer)
    else:
        test(sample())
        test(sample(),True)
        with tempfile.TemporaryDirectory() as tmp:
            try:w.extract(sample(True),Path(tmp)/'test')
            except RuntimeError as e:assert str(e)=='unsafe archive entry'
            else:raise AssertionError('unsafe archive accepted')
        print('PASS unsafe path rejected')
