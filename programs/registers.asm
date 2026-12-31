; The Fibonacci numbers, in registers
        A = 0
        B = 1
        D = 1
        C = 12      ; how many

repeat
        OUT A
        swap A, B with D
        B += A      ; both of them, now that they have changed places
        D = 1
        C -= D
while C
        HLT
