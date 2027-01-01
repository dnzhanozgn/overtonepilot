"""Yalnız WAV: AbletonMCP'nin ölçüm işçisinin PyAV'den kullandığı kadarı."""
import struct
from array import array
from fractions import Fraction
from types import SimpleNamespace as N
_L={1:('mono',['FC']),2:('stereo',['FL','FR'])}
class _Layout:
    def __init__(s,n): s.name,names=_L.get(n,(f'{n}c',[f'CH{i+1}' for i in range(n)])); s.channels=[N(name=x) for x in names]
    def __eq__(s,o): return s.name==o.name
class _Box:
    def __init__(s,h):
        if h.read(4) not in(b'RIFF',b'RF64'): raise ValueError('not a WAV file')
        h.read(4)
        if h.read(4)!=b'WAVE': raise ValueError('not a WAV file')
        fmt=None
        while True:
            head=h.read(8)
            if len(head)<8: raise ValueError('no audio data')
            k,size=struct.unpack('<4sI',head)
            if k==b'fmt ': fmt=h.read(size); h.read(size&1)
            elif k==b'data': break
            else: h.seek(size+(size&1),1)
        tag,ch,rate,_,align,bits=struct.unpack('<HHIIHH',fmt[:16])
        if tag==0xFFFE: tag=struct.unpack('<H',fmt[24:26])[0]
        if (tag,bits) not in {(1,16),(1,24),(1,32),(3,32),(3,64)}: raise ValueError('unsupported WAV encoding')
        here=h.tell(); h.seek(0,2); size=min(size,h.tell()-here); h.seek(here)
        s.h,s.ch,s.rate,s.align,s.bits,s.left,s.tag=h,ch,rate,align,bits,size//align,tag
        name=f"pcm_{'f' if tag==3 else 's'}{bits}le"
        s.layout=_Layout(ch); s.format=N(name='wav')
        cc=N(thread_count=1,sample_rate=rate,layout=s.layout,name=name)
        s.streams=N(audio=[N(codec_context=cc,index=0,duration=s.left,time_base=Fraction(1,rate))])
    def __enter__(s): return s
    def __exit__(s,*a): pass
    def decode(s,_):
        while s.left:
            n=min(s.left,65536); raw=s.h.read(n*s.align); n=len(raw)//s.align
            if not n: return
            s.left-=n; raw=raw[:n*s.align]
            if s.tag==3: d=array('f' if s.bits==32 else 'd',raw)
            else:
                if s.bits==24:
                    b=bytearray(n*s.ch*4); b[1::4]=raw[0::3]; b[2::4]=raw[1::3]; b[3::4]=raw[2::3]; raw=bytes(b)
                d=array('h' if s.bits==16 else 'i',raw); k=1/(32768 if s.bits==16 else 2147483648); d=array('d',[x*k for x in d])
            d=array('d',d)
            yield N(sample_rate=s.rate,layout=s.layout,is_corrupt=False,samples=n,planes=[d[c::s.ch].tobytes() for c in range(s.ch)])
def open(h,format=None,options=None): return _Box(h)
class AudioResampler:
    def __init__(s,**k): pass
    def resample(s,f): return [f]
