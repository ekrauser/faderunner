import sys,fitz
# crop.py pdf png x1 y1 x2 y2 dpi  (board mm)
d=fitz.open(sys.argv[1]); p=d[0]; x1,y1,x2,y2=[(float(v)+50)*72/25.4 for v in sys.argv[3:7]]
p.get_pixmap(dpi=int(sys.argv[7]),clip=fitz.Rect(x1,y1,x2,y2)).save(sys.argv[2])
