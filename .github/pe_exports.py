# Exit 0 when a Windows DLL exports the given name (Metamod finds a plugin through GetProcAddress("CreateInterface")).
# usage: python pe_exports.py <dll> <name>
import struct, sys

data = open(sys.argv[1], 'rb').read()
pe = struct.unpack_from('<I', data, 0x3C)[0]
sections, opt_size = struct.unpack_from('<H', data, pe + 6)[0], struct.unpack_from('<H', data, pe + 20)[0]
opt = pe + 24
export_rva = struct.unpack_from('<I', data, opt + (112 if struct.unpack_from('<H', data, opt)[0] == 0x20B else 96))[0]

def offset(rva):
    for i in range(sections):
        s = pe + 24 + opt_size + 40 * i
        size, va, _, raw = struct.unpack_from('<IIII', data, s + 8)
        if va <= rva < va + size:
            return rva - va + raw
    raise SystemExit('rva outside every section')

if export_rva == 0:
    sys.exit(f'{sys.argv[1]} exports nothing')
d = offset(export_rva)
count, names = struct.unpack_from('<I', data, d + 24)[0], offset(struct.unpack_from('<I', data, d + 32)[0])
exported = set()
for i in range(count):
    n = offset(struct.unpack_from('<I', data, names + 4 * i)[0])
    exported.add(data[n:data.index(b'\0', n)].decode())
sys.exit(0 if sys.argv[2] in exported else f'{sys.argv[1]} does not export {sys.argv[2]}')
