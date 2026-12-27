"""Original 16 px reactions. Bake them into the companion at build time, with no runtime font or network."""
from struct import pack
from zlib import crc32, compress

# Highlight, base and lower edge. The dark outline also works over the vanilla chat HUD.
PALETTES = {
    'sun': ('fff5ab', 'ffce46', 'fa9032'), 'peach': ('ffe0ac', 'ffa870', 'e86750'),
    'rose': ('ffdedc', 'ff92a9', 'db5374'), 'sky': ('e5fcff', '83e0ff', '3d9adb'),
    'mint': ('deffc7', '94ec93', '3ab885'), 'berry': ('f2d9ff', 'cdadfb', '9563d0'),
    'red': ('ffb685', 'ff7054', 'db3946'), 'ice': ('f8ffff', 'dee7f8', '8aadd6'),
}
INK, WHITE, PINK, BLUSH, DROP = '34233d', 'fffdf7', 'f34a72', 'ff865e', '31b8fa'
FACES = [
    ('开心', 'sun', 'dot', 'smile'), ('大笑', 'sun', 'happy', 'laugh'), ('笑哭', 'sun', 'tears', 'laugh'),
    ('喜欢', 'rose', 'love', 'smile'), ('眨眼', 'peach', 'wink', 'grin'), ('得意', 'sun', 'shades', 'smirk'),
    ('害羞', 'rose', 'soft', 'smile'), ('调皮', 'peach', 'wink', 'tongue'), ('期待', 'sun', 'spark', 'laugh'),
    ('惊讶', 'sky', 'round', 'o'), ('震惊', 'berry', 'dot', 'wow'), ('疑惑', 'mint', 'ask', 'line'),
    ('无语', 'ice', 'flat', 'line'), ('尴尬', 'sun', 'sweat', 'grin'), ('委屈', 'sky', 'round', 'sad'),
    ('大哭', 'sky', 'cry', 'wow'), ('生气', 'red', 'mad', 'sad'), ('抓狂', 'red', 'angry', 'shout'),
    ('晕了', 'berry', 'cross', 'wavy'), ('困了', 'berry', 'flat', 'o'), ('呆住', 'mint', 'dot', 'line'),
    ('坏笑', 'berry', 'mad', 'smirk'), ('捂脸', 'peach', 'happy', 'hide'), ('加油', 'mint', 'happy', 'grin'),
]


class Sprite:
    def __init__(self):
        self.p = [[''] * 16 for _ in range(16)]

    def box(self, x, y, w=1, h=1, color=INK):
        assert 0 <= x < x + w <= 16 and 0 <= y < y + h <= 16
        for row in self.p[y:y+h]:
            row[x:x+w] = [color] * w

    def png(self):
        def chunk(key, data):
            return pack('>I', len(data)) + key + data + pack('>I', crc32(key + data))
        rows = b''.join(b'\0' + b''.join(bytes.fromhex(c + 'ff' if c else '00000000') for c in row)
                       for row in self.p)
        return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', pack('>IIBBBBB', 16, 16, 8, 6, 0, 0, 0))
                + chunk(b'IDAT', compress(rows, 9)) + chunk(b'IEND', b''))


def face(palette, eyes, mouth):
    tile = Sprite()
    box = tile.box
    light, base, edge = PALETTES[palette]
    for y, x in enumerate([4, 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 4]):
        box(x, y, 16 - x * 2)
        if y in (0, 15):
            continue
        left = x + (2 if y in (1, 14) else 1)
        box(left, y, 16 - left * 2, 1, edge if y > 12 else light if y == 1 else base)
        if 2 <= y <= 12:
            box(15-left, y, color=edge)
    box(3, 2, 3, 1, light)
    box(2, 3, 1, 2, light)
    for x in (2, 11):
        box(x, 9, 3, 1, PINK if palette == 'rose' else BLUSH)
    for x in (4, 11):
        side = -1 if x == 4 else 1
        if eyes in ('happy', 'tears', 'cry') or (x == 11 and eyes == 'wink'):
            box(x-1, 6, 3)
            box(x-2, 7)
            box(x+2, 7)
            if eyes == 'tears':
                box(x+side*2-1, 8, 2, 3, DROP)
                box(x+side*2-1, 8, color=WHITE)
            if eyes == 'cry':
                box(x-1, 7, 3, 7, DROP)
                box(x-1, 8, 1, 4, WHITE)
        elif eyes == 'shades':
            box(1, 5, 14)
            box(x-2, 5, 5, 3)
            box(x-1, 8, 3)
            box(x-1, 6, color=WHITE)
        elif eyes == 'love':
            box(x-2, 5, 2, 3, 'd41b5d')
            box(x+1, 5, 2, 3, 'd41b5d')
            box(x-1, 6, 3, 3, 'd41b5d')
            box(x, 9, color='d41b5d')
            box(x-1, 6, color=WHITE)
        elif eyes == 'spark':
            box(x-2, 6, 5, 1, 'cc5d40')
            box(x, 4, 1, 5, 'cc5d40')
            box(x-1, 6, 3, 1, WHITE)
            box(x, 5, 1, 3, WHITE)
        elif eyes == 'round':
            box(x-2, 5, 5, 4, WHITE)
            box(x-1, 5, 3, 4)
            box(x-1, 5, color=WHITE)
        elif eyes in ('flat', 'soft'):
            box(x-2, 6, 4, 2 if eyes == 'flat' else 1)
            if eyes == 'soft':
                box(x-1, 7, 2)
        elif eyes == 'cross':
            for d in range(-2, 3):
                box(x+d, 6+d)
                box(x+d, 6-d)
        else:
            box(x-1 if side < 0 else x, 5 if eyes not in ('mad', 'angry') else 6, 2, 3)
            if eyes in ('mad', 'angry'):
                for i in range(4):
                    box(x+side*(2-i), 3+i, 2, 2)
            if eyes == 'ask' and x == 11:
                box(x-1, 2, 4)
                box(x-2, 3, 2)
            if eyes == 'sweat' and x == 11:
                box(12, 1, 2, 6, DROP)
                box(11, 3, 4, 3, DROP)
                box(12, 3, 1, 2, WHITE)

    if mouth in ('smile', 'sad', 'tongue', 'smirk'):
        y = 11 if mouth == 'sad' else 10
        box(5, y)
        box(10, y)
        box(6, 10 if mouth == 'sad' else 11, 4)
        if mouth == 'tongue':
            box(7, 11, 3, 3, PINK)
            box(8, 11, 1, 2, 'bf3159')
        if mouth == 'smirk':
            box(5, 10, 3, 1, base)
            box(10, 9, 2, 2)
    elif mouth in ('laugh', 'grin', 'shout'):
        box(4, 9, 8, 3)
        box(5, 12, 6)
        if mouth == 'grin':
            box(5, 10, 6, 2, WHITE)
        else:
            box(6, 12, 4, 1, PINK)
            if mouth == 'shout':
                box(5, 9, 6, 1, WHITE)
    elif mouth in ('wow', 'o'):
        box(6, 9, 4, 5 if mouth == 'wow' else 3)
        if mouth == 'wow':
            box(7, 12, 2, 1, PINK)
    elif mouth == 'wavy':
        for x in range(5, 11):
            box(x, 10+x%2, 1, 2)
    elif mouth == 'hide':
        box(4, 10, 8)
        for x in (5, 10):
            box(x-2, 8, 5, 6, edge)
            box(x-2, 8, 4, 5, light)
            box(x, 7, 1, 4, WHITE)
    else:
        box(5, 11, 6)
    return tile

# Symbols use the same beveled outline as the faces. Each string is a row of the silhouette.
SYMBOLS = [
    ('爱心','red','..####..####./.############/##############/##############/##############/.############/..##########/...########/....######/.....####/......##'),
    ('破防','rose','..####..####./.######.#####/######..######/#####..#######/######..######/.######..####/..####..####/...##..###/....##.##/.....#.##/......#'),
    ('赞','sun','......##/......###/......###/.....####/....#####/###.#########/###.##########/###.#########/###.#########/###.########/###.########/###..######'),
    ('收到','mint','...........##/..........###/.........####/........####/.......####/##....####/###..####/########/.######/..####/...##'),
    ('不行','red','.##......##/####....####/#####..#####/.##########/..########/...######/...######/..########/.##########/#####..#####/####....####/.##......##'),
    ('闪电','sun','......######/.....######/....######/...######/..######/.######/############/..#########/....######/...######/...#####/..####/..##/.#'),
    ('星星','sun','......##/......##/.....####/.....####/##############/.############/..##########/...########/...########/...########/..####..####/..###....###/.##........##'),
    ('火焰','peach','.......#/......###/......####/.....#####/..#.#######/..#########.#/.############/.#####..#####/#####....####/####......###/.####....###/..###....##/...######'),
    ('宝石','sky','...########/..##########/.############/##############/.############/..##########/...########/....######/.....####/......##'),
    ('小花','rose','.....####/....######/....######/.##.######.##/##############/##############/##############/.############/..####..####/..##########/..##########/...###..###'),
    ('音乐','berry','.......######/.....########/.....########/.....###...##/.....##....##/.....##....##/.....##....##/.....##.#####/..#####.#####/.######.####/######/.####'),
    ('月亮','ice','.....#####/...#####/..####/.####/.###/####/####/####/.####.......#/.#####....###/..###########/...#########/.....#####'),
]


def symbol(name, palette, pattern):
    tile = Sprite()
    rows = pattern.split('/')
    ox, oy = (16 - max(map(len, rows))) // 2, (16 - len(rows)) // 2
    pixels = {(ox+x,oy+y) for y,row in enumerate(rows) for x,c in enumerate(row) if c == '#'}
    for x,y in pixels:
        tile.box(x-1, y-1, 3, 3)
    light, base, edge = PALETTES[palette]
    for x,y in pixels:
        c = edge if (x,y+1) not in pixels or (x+1,y) not in pixels else base
        if (x,y-1) not in pixels or (x-1,y) not in pixels:
            c = light
        tile.box(x,y,color=c)
    if name == '小花':
        tile.box(6,6,4,4,'ffcd37')
        tile.box(6,6,2,2,WHITE)
    if name == '火焰':
        tile.box(6,8,3,6,'ffdb3a')
        tile.box(5,10,5,3,'ffdb3a')
        tile.box(7,10,1,3,WHITE)
    if name == '宝石':
        tile.box(2,6,12,1,'3099de')
        tile.box(6,3,4,3,light)
        tile.box(7,7,2,4,WHITE)
    return tile


def bundled_icons():
    tiles = [(n, face(*style)) for n,*style in FACES]
    tiles.extend((n, symbol(n,p,s)) for n,p,s in SYMBOLS)
    encoded = [tile.png() for _,tile in tiles]
    names = [n for n,_ in tiles]
    assert len(set(encoded)) == len(set(names)) == len(tiles) == 36
    assert all(len(data) <= 4096 for data in encoded)
    prefix = 'mc/chatstartup/pixels/'
    yield prefix+'index.txt', ('\n'.join(names)+'\n').encode('utf8')
    for i,data in enumerate(encoded):
        yield prefix+str(i)+'.png', data
