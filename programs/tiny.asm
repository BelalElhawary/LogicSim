; The primes below 50, in a language built from nothing but tiny.json
last = 50

function prime(n)
    d = 2
    while d * d <= n
        if n % d == 0
            return 0
        end
        d = d + 1
    end
    return 1
end

for i = 2 to last - 1
    if prime(i)
        show i
    end
next
