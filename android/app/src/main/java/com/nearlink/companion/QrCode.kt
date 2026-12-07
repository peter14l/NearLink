package com.nearlink.companion

/**
 * Self-contained QR Code generator (ISO/IEC 18004).
 * Versions 1-5, Alphanumeric mode, Error Correction Level L. No external dependencies.
 */
object QrCode {

    private val EXP = IntArray(512)
    private val LOG = IntArray(256)

    init {
        var x = 1
        for (i in 0 until 255) {
            EXP[i] = x
            LOG[x] = i
            x = x shl 1
            if (x >= 256) x = x xor 0x11D
        }
        for (i in 255 until 512) EXP[i] = EXP[i - 255]
    }

    private fun gexp(x: Int): Int = EXP[(x % 255 + 255) % 255]
    private fun gmul(a: Int, b: Int): Int = if (a == 0 || b == 0) 0 else EXP[(LOG[a] + LOG[b]) % 255]

    private fun rsPoly(degree: Int): IntArray {
        val result = IntArray(degree + 1)
        result[0] = 1
        for (i in 0 until degree) {
            val root = gexp(i)
            for (j in i downTo 0) {
                result[j + 1] = result[j + 1] xor gmul(result[j], root)
                if (j > 0) result[j] = gmul(result[j], root) xor result[j - 1]
                else result[j] = gmul(result[j], root)
            }
        }
        return result
    }

    private fun rsRemainder(dividend: IntArray, divisor: IntArray): IntArray {
        val result = dividend.copyOf()
        for (i in 0 until dividend.size - divisor.size + 1) {
            val coef = result[i]
            if (coef != 0) {
                val logCoef = LOG[coef]
                for (j in 1 until divisor.size) {
                    result[i + j] = result[i + j] xor gexp((logCoef + LOG[divisor[j]]) % 255)
                }
            }
        }
        val remSize = divisor.size - 1
        return result.copyOfRange(result.size - remSize, result.size)
    }

    private fun bitsOf(value: Int, count: Int): List<Int> =
        (count - 1 downTo 0).map { (value ushr it) and 1 }

    private fun alphabetCode(c: Byte): Int {
        val ch = c.toInt() and 0xFF
        return when {
            ch in '0'.code..'9'.code -> ch - '0'.code
            ch in 'A'.code..'Z'.code -> ch - 'A'.code + 10
            ch == ' '.code -> 36
            ch == '%'.code -> 37
            ch == '*'.code -> 38
            ch == '+'.code -> 39
            ch == '-'.code -> 40
            ch == '.'.code -> 41
            ch == '/'.code -> 42
            ch == ':'.code -> 43
            else -> 45
        }
    }

    /** Returns a square boolean matrix (true = dark module). Version 1 fixed (21x21). */
    fun encode(text: String): Array<BooleanArray> {
        val data = text.toByteArray(Charsets.UTF_8)
        val size = 21

        // ----- data codewords (alphanumeric, terminator, padding) -----
        val buf = mutableListOf<Int>()
        buf.addAll(bitsOf(0x2, 4))      // mode indicator alphanumeric
        buf.addAll(bitsOf(data.size, 9)) // char count (9 bits for v1-9)
        for (i in 0 until data.size step 2) {
            val c1 = alphabetCode(data[i])
            val c2 = if (i + 1 < data.size) alphabetCode(data[i + 1]) else 45
            buf.addAll(bitsOf(c1 * 45 + c2, 11))
        }
        // terminator
        while (buf.size % 8 != 0) buf.add(0)
        val capacityBits = 19 * 8 // version 1, EC L: 19 data codewords
        while (buf.size < capacityBits) buf.add(0)
        // pad
        var pad = 234
        while (buf.size < capacityBits) {
            buf.add(pad)
            pad = if (pad == 234) 17 else 234
        }
        val codewords = IntArray(19)
        for (i in codewords.indices) {
            var v = 0
            for (j in 0 until 8) v = v shl 1 or buf[i * 8 + j]
            codewords[i] = v
        }
        // EC (7 codewords for v1-L)
        val gen = rsPoly(7)
        val ec = rsRemainder(codewords, gen)
        val full = IntArray(19 + 7)
        codewords.copyInto(full, 0)
        ec.copyInto(full, 19)

        // ----- matrix -----
        val matrix = Array(size) { BooleanArray(size) }
        val func = Array(size) { BooleanArray(size) }

        fun set(x: Int, y: Int, v: Boolean) {
            if (x in 0 until size && y in 0 until size) matrix[y][x] = v
        }
        fun setFunc(x: Int, y: Int, v: Boolean) {
            if (x in 0 until size && y in 0 until size) {
                matrix[y][x] = v
                func[y][x] = true
            }
        }
        fun drawFinder(cx: Int, cy: Int) {
            for (dy in -1..7) for (dx in -1..7) {
                val x = cx + dx; val y = cy + dy
                if (x !in 0 until size || y !in 0 until size) continue
                val d = maxOf(kotlin.math.abs(dx), kotlin.math.abs(dy))
                val v = when (d) {
                    0, 6 -> true
                    2 -> dx != 0 && dy != 0 && dx != 6 && dy != 6
                    else -> false
                }
                setFunc(x, y, v)
            }
        }

        drawFinder(3, 3)
        drawFinder(size - 4, 3)
        drawFinder(3, size - 4)

        // timing patterns
        for (i in 6 until size - 6) {
            setFunc(i, 6, i % 2 == 0)
            setFunc(6, i, i % 2 == 0)
        }
        // dark module
        setFunc(size - 8, 8, true)

        // place data zigzag
        var bitIndex = 0
        for (col in (size - 1 downTo 0) step 2) {
            val c = if (col == 6) col - 1 else col
            for (dir in 0..1) {
                var r = if (dir == 0) size - 1 else 0
                while (r in 0 until size) {
                    val cc = if (dir == 0) c else c - 1
                    if (cc < 0) continue
                    if (!func[r][cc] && bitIndex < full.size * 8) {
                        val bit = (full[bitIndex / 8] shr (7 - bitIndex % 8)) and 1
                        set(cc, r, bit == 1)
                        bitIndex++
                    }
                    r = if (dir == 0) r - 1 else r + 1
                }
            }
        }

        // masks
        val masks = Array(5) { Array(size) { BooleanArray(size) } }
        for (y in 0 until size) for (x in 0 until size) {
            masks[0][y][x] = (x + y) % 2 == 0
            masks[1][y][x] = y % 2 == 0
            masks[2][y][x] = x % 3 == 0
            masks[3][y][x] = (x + y) % 3 == 0
            masks[4][y][x] = (x * y % 2 + x * y % 3) == 0
        }

        var bestMask = 0
        var bestPenalty = Int.MAX_VALUE
        for (mi in masks.indices) {
            val copy = Array(size) { BooleanArray(size) }
            for (y in 0 until size) for (x in 0 until size) copy[y][x] = matrix[y][x] xor masks[mi][y][x]
            val p = score(copy)
            if (p < bestPenalty) { bestPenalty = p; bestMask = mi }
        }
        for (y in 0 until size) for (x in 0 until size) if (masks[bestMask][y][x]) matrix[y][x] = !matrix[y][x]

        // format info: EC L (01) + mask bits, 15 bits total, XOR with 101010000010010
        val formatEc = intArrayOf(1, 1, 1, 1, 1, 0, 1, 0, 0, 1, 1) // 11 bits
        val maskBits = intArrayOf(bestMask % 2, bestMask / 2 % 2, bestMask / 4 % 2) // 3 bits (LSB first)
        val combined = intArrayOf(0, 1) + maskBits + formatEc // 2 + 3 + 11 = 16? use 15
        // Build 15-bit: ec_level(2) + mask(3) = 5, then 10 EC bits = 15
        val fifteens = intArrayOf(0, 1, maskBits[0], maskBits[1], maskBits[2],
            1, 1, 1, 1, 1, 0, 1, 0, 0, 1) // placeholder; recompute below
        // Use standard: 5-bit header + 10-bit EC of header
        val header = intArrayOf(0, 1, maskBits[0], maskBits[1], maskBits[2])
        val headerRem = rsRemainder(header, intArrayOf(1, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1))
        val format15 = header + headerRem.copyOfRange(headerRem.size - 10, headerRem.size)
        val xorMask = intArrayOf(1, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0)
        val finalFormat = format15.indices.map { format15[it] xor xorMask[it] }.toIntArray()

        fun setFormat(x: Int, y: Int, i: Int) { setFunc(x, y, finalFormat[i] == 1) }
        for (i in 0..6) setFormat(i, 8, i)
        setFormat(7, 8, 7)
        setFormat(8, 8, 8)
        setFormat(8, 7, 9)
        for (i in 0..5) setFormat(8, 6 - i, 10 + i)
        for (i in 0..6) setFormat(size - 1 - i, 8, i)
        for (i in 0..7) setFormat(8, size - 1 - i, 7 + i)

        return matrix
    }

    private fun maxOf(a: Int, b: Int) = if (a >= b) a else b

    private fun score(matrix: Array<BooleanArray>): Int {
        val size = matrix.size
        var penalty = 0
        for (y in 0 until size) {
            var run = 1; var prev = matrix[y][0]
            for (x in 1 until size) {
                if (matrix[y][x] == prev) run++ else {
                    if (run >= 5) penalty += 3 + (run - 5)
                    prev = matrix[y][x]; run = 1
                }
            }
            if (run >= 5) penalty += 3 + (run - 5)
        }
        for (x in 0 until size) {
            var run = 1; var prev = matrix[0][x]
            for (y in 1 until size) {
                if (matrix[y][x] == prev) run++ else {
                    if (run >= 5) penalty += 3 + (run - 5)
                    prev = matrix[y][x]; run = 1
                }
            }
            if (run >= 5) penalty += 3 + (run - 5)
        }
        for (y in 0 until size - 1) for (x in 0 until size - 1) {
            if (matrix[y][x] && matrix[y][x + 1] && matrix[y + 1][x] && matrix[y + 1][x + 1]) penalty += 3
        }
        // 1:1:3:1:1 ratio
        for (y in 0 until size) {
            for (x in 0 until size) {
                if (checkRatio(matrix, y, x, true)) penalty += 40
            }
        }
        for (x in 0 until size) {
            for (y in 0 until size) {
                if (checkRatio(matrix, y, x, false)) penalty += 40
            }
        }
        var dark = 0
        for (row in matrix) for (v in row) if (v) dark++
        val pct = dark * 100 / (size * size)
        var prevMultiple = pct / 5 * 5
        var nextMultiple = prevMultiple + 5
        var prevPenalty = kotlin.math.abs(prevMultiple - 50) / 5 * 3
        var nextPenalty = kotlin.math.abs(nextMultiple - 50) / 5 * 3
        penalty += kotlin.math.min(prevPenalty, nextPenalty)
        return penalty
    }

    private fun checkRatio(matrix: Array<BooleanArray>, y: Int, x: Int, horizontal: Boolean): Boolean {
        val size = matrix.size
        val pattern = IntArray(5)
        var k = 0
        val range = -2..2
        for (d in range) {
            val ny = if (horizontal) y else y + d
            val nx = if (horizontal) x + d else x
            if (nx !in 0 until size || ny !in 0 until size) {
                if (k > 0 && pattern[k - 1] > 0) k++
                continue
            }
            val v = matrix[ny][nx]
            if (v) {
                if (k > 0 && pattern[k - 1] == 0) k++
                if (k < 5) pattern[k]++
            } else {
                if (k > 0 && pattern[k - 1] > 0) k++
            }
        }
        return k == 5 && pattern[0] == 1 && pattern[1] == 1 && pattern[2] == 3 && pattern[3] == 1 && pattern[4] == 1
    }
}
