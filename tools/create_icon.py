"""Generate the application's own cube icon using only Python's standard library."""
from pathlib import Path
import struct
import zlib


def chunk(kind, data):
    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)


def inside(x, y, points):
    hit = False
    j = len(points) - 1
    for i, (xi, yi) in enumerate(points):
        xj, yj = points[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / (yj - yi) + xi:
            hit = not hit
        j = i
    return hit


def png(size):
    faces = [
        ([(16, 2), (29, 9), (16, 16), (3, 9)], (245, 245, 245, 255)),
        ([(3, 10), (15, 17), (15, 30), (3, 23)], (180, 180, 180, 255)),
        ([(17, 17), (29, 10), (29, 23), (17, 30)], (110, 110, 110, 255)),
    ]
    pixels = bytearray()
    samples = [(0.25, 0.25), (0.75, 0.25), (0.25, 0.75), (0.75, 0.75)]
    for y in range(size):
        pixels.append(0)
        for x in range(size):
            colors = []
            for dx, dy in samples:
                point = ((x + dx) * 32 / size, (y + dy) * 32 / size)
                colors.append(next((color for points, color in faces if inside(*point, points)), (0, 0, 0, 0)))
            alpha = sum(color[3] for color in colors)
            rgb = [round(sum(color[channel] * color[3] for color in colors) / alpha) if alpha else 0 for channel in range(3)]
            pixels.extend((*rgb, round(alpha / 4)))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(bytes(pixels), 9)) + chunk(b'IEND', b''))


sizes = (16, 32, 48, 256)
images = [png(size) for size in sizes]
offset = 6 + 16 * len(sizes)
directory = bytearray(struct.pack('<HHH', 0, 1, len(sizes)))
for size, data in zip(sizes, images):
    directory.extend(struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(data), offset))
    offset += len(data)
target = Path(__file__).resolve().parents[1] / 'src/CraftBoard/Assets/CraftBoard.ico'
target.parent.mkdir(parents=True, exist_ok=True)
target.write_bytes(bytes(directory) + b''.join(images))
print(target)
