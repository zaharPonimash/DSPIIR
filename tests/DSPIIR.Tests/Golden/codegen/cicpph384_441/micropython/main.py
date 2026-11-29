# Пример для MicroPython (RP2040, ESP32): обработка блоками и замер времени.
import time
import resampler_mpy as rs
from cicpph384_441_design import DESIGN

chain = rs.build(DESIGN)
block = [((i * 2731) % 65536) - 32768 for i in range(64)]
t0 = time.ticks_us()
n_out = 0
for _ in range(20):
    n_out += len(chain.process(block))
dt = time.ticks_diff(time.ticks_us(), t0)
print('cicpph384_441:', n_out, 'вых. отсчетов за', dt, 'мкс')
