; (5 + 3) * 2 - 1 = 15, which the display shows as 0F
result = 3          ; a place in RAM

        LDI 5
        ADD 3
        MUL 2
        STA result
        LDI 0       ; forget it...
        LDA result  ; ...and get it back
        SUB 1
        OUT
