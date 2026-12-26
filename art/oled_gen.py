"""Packs the screens' art into firmware/stm32/src/fr_art.h.
Run: uv run --with pillow python art/oled_gen.py [preview folder]   (logo_gen.py runs this too)
Sources, one character a pixel, # lit and . dark, drawn by hand: oled_splash.txt (128 by 64) and
oled_mark.txt (32 by 32). Edit those and run this again. The previews are drawn from the bytes
in the written header, not from the sources, and the run fails if the two disagree."""
import re,sys
from pathlib import Path
ART=Path(__file__).resolve().parent; HEADER=ART.parent/'firmware/stm32/src/fr_art.h'
PICTURES=[('fr_art_splash','oled_splash.txt',128,64,'The start-up picture, 128 by 64: 8 pages of 128 bytes.'),
          ('fr_art_mark','oled_mark.txt',32,32,'The mark, 32 by 32: 4 pages of 32 bytes.')]
def read(file,w,h):
    rows=(ART/file).read_text().split()
    assert len(rows)==h and all(len(r)==w and set(r)<=set('#.') for r in rows),f'{file} is not {w} by {h} of # and .'
    return rows
def pack(rows,w,h): return [sum((rows[p*8+b][x]=='#')<<b for b in range(8)) for p in range(h//8) for x in range(w)]
def unpack(data,w,h): return [''.join('#' if data[y//8*w+x]>>(y%8)&1 else '.' for x in range(w)) for y in range(h)]
def main(out=None):
    o=['/* Art for the displays. Written by art/oled_gen.py from art/oled_splash.txt and',
       ' * the other art/oled_*.txt: change those, not this.',' *',
       " * The layout is the controllers' page format, as in fr_display.h: page after page",
       ' * from the top, column 0 first, bit 0 the top row of the page, 1 lit. */',
       '#pragma once','','#include <stdint.h>','',
       '/* A file may include this and draw only some of them. */',
       '#if defined(__GNUC__)','#define FR_ART_UNUSED __attribute__((unused))','#else','#define FR_ART_UNUSED','#endif','']
    for name,file,w,h,what in PICTURES:
        data=pack(read(file,w,h),w,h); o+=[f'/* {what} */',f'static const uint8_t {name}[{len(data)}] FR_ART_UNUSED = {{']
        for p in range(h//8):
            o.append(f'    /* page {p} */'); row=data[p*w:p*w+w]
            o+=['    '+' '.join(f'0x{b:02X},' for b in row[i:i+16]) for i in range(0,w,16)]
        o+=['};','']
    HEADER.write_text('\n'.join(o))
    text=HEADER.read_text(); seen={}
    for name,file,w,h,_ in PICTURES:
        size,body=re.search(name+r'\[(\d+)\][^{]*\{(.*?)\};',text,re.S).groups()
        data=[int(b,16) for b in re.findall(r'0x([0-9A-F]{2})',body)]; seen[name]=unpack(data,w,h)
        assert len(data)==int(size)==w*h//8 and seen[name]==read(file,w,h),name+' does not come back as drawn'
        print(name,len(data),'bytes,',sum(bin(b).count('1') for b in data)*100//(w*h),'% lit')
    if out:
        from PIL import Image
        out.mkdir(parents=True,exist_ok=True)
        for name,file,w,h,_ in PICTURES:
            im=Image.new('RGB',(w,h)); im.putdata([(225,240,255) if c=='#' else (6,8,12) for r in seen[name] for c in r])
            k=1280//w if w>32 else 16 if h==32 else 6; im.resize((w*k,h*k),0).save(out/f'{name}.png')
if __name__=='__main__': main(Path(sys.argv[1]) if len(sys.argv)>1 else None)
