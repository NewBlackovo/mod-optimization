"""Compute SHA256 of method IL bodies (same bytes as MethodBody.GetILAsByteArray).

Usage: python3 -I ilhash.py <assembly.dll> <Namespace.Type::Method[/paramcount]> ...
Also prints the SHA256 of the whole file.
"""
import hashlib
import sys

import dnfile


def il_bytes(pe, rva):
    off = pe.get_offset_from_rva(rva)
    data = pe.__data__
    first = data[off]
    if first & 0x3 == 0x2:  # tiny header
        size = first >> 2
        return bytes(data[off + 1: off + 1 + size])
    flags_size = int.from_bytes(data[off:off + 2], "little")
    header_size = (flags_size >> 12) * 4
    code_size = int.from_bytes(data[off + 4:off + 8], "little")
    return bytes(data[off + header_size: off + header_size + code_size])


def type_name(t):
    ns = str(t.TypeNamespace) if t.TypeNamespace else ""
    return (ns + "." if ns else "") + str(t.TypeName)


def main():
    path = sys.argv[1]
    with open(path, "rb") as f:
        print("file_sha256", hashlib.sha256(f.read()).hexdigest().upper())
    pe = dnfile.dnPE(path)
    tables = pe.net.mdtables
    types = tables.TypeDef.rows
    nested = {}
    if tables.NestedClass:
        for row in tables.NestedClass.rows:
            nested[row.NestedClass.row_index] = row.EnclosingClass.row_index
    methods = {}
    for ti, t in enumerate(types, start=1):
        name = type_name(t)
        parent = nested.get(ti)
        while parent:
            name = type_name(types[parent - 1]) + "+" + name
            parent = nested.get(parent)
        for m in t.MethodList:
            row = m.row
            methods.setdefault((name, str(row.Name)), []).append(row)
    for query in sys.argv[2:]:
        spec, _, count = query.partition("/")
        tname, _, mname = spec.partition("::")
        rows = methods.get((tname, mname), [])
        if count:
            rows = [r for r in rows if len(r.ParamList) == int(count)]
        if not rows:
            print(query, "NOT FOUND")
            continue
        for r in rows:
            if not r.Rva:
                print(query, "no body")
                continue
            body = il_bytes(pe, r.Rva)
            print(query, "params=%d" % len(r.ParamList), hashlib.sha256(body).hexdigest().upper())


if __name__ == "__main__":
    main()
