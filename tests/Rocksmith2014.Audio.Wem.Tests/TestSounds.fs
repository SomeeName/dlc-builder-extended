module TestSounds

/// Bursts of noise over a triangle wave. Uses only whole numbers, so that it is the same on every machine.
let create (channels: int) (frames: int) : int16 array =
    let mutable state = 1u

    Array.init (frames * channels) (fun index ->
        let frame = index / channels
        let channel = index % channels
        state <- state * 1103515245u + 12345u

        let noise = int (state >>> 16) - 32768
        let burst = max 0 (4000 - frame % 9000)
        let period = 200 + 150 * channel
        let triangle = abs (frame % period - period / 2) * 16000 / period - 4000
        int16 (noise / 8 * burst / 4000 + triangle))

/// Noise through a simple low-pass filter whose limit and level change every 6000 samples. Stereo.
let createNoise (seed: uint32) (frames: int) : int16 array =
    let mutable state = seed
    let mutable divisor = 1
    let mutable level = 1
    let last = [| 0; 0 |]

    let next () =
        state <- state * 1103515245u + 12345u
        int (state >>> 16)

    Array.init (frames * 2) (fun index ->
        if index % 12000 = 0 then
            divisor <- 1 + next () % 24
            level <- 1 + next () % 8

        let channel = index % 2
        last[channel] <- last[channel] + (next () - 32768 - last[channel]) / divisor
        int16 (last[channel] / level))
