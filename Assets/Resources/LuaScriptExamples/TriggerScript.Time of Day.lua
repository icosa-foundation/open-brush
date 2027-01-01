Settings = {
    description="Fade the lighting from dawn through dusk to moonlight."
}

-- Fade through dawn, noon, sunset and moonlight. Use lit brushes or models.
-- Trigger again to restart from the current lighting. Reset restores the sketch.
Parameters = {
    seconds = { label = "Seconds per phase", type = "float", min = 0.5, max = 15, default = 3 }
}

local sky = {
    { Color:New(0.36, 0.25, 0.34), Color:New(1, 0.58, 0.40), Color:New(0.38, 0.42, 0.68) },
    { Color:New(0.55, 0.60, 0.68), Color:New(1, 0.98, 0.90), Color:New(0.66, 0.78, 1) },
    { Color:New(0.31, 0.18, 0.25), Color:New(1, 0.39, 0.12), Color:New(0.50, 0.20, 0.46) },
    { Color:New(0.08, 0.10, 0.20), Color:New(0.28, 0.44, 0.82), Color:New(0.12, 0.14, 0.32) }
}

local step, steps, start
local function fade()
    local phase = math.floor(step / steps) + 1
    local from, to = sky[phase - 1] or start, sky[phase]
    local t = (step % steps + 1) / steps
    Sketch.ambientLightColor = Color:Lerp(from[1], to[1], t)
    Sketch.mainLightColor = Color:Lerp(from[2], to[2], t)
    Sketch.secondaryLightColor = Color:Lerp(from[3], to[3], t)
    step = step + 1
end

function OnTrigger()
    start = { Sketch.ambientLightColor, Sketch.mainLightColor, Sketch.secondaryLightColor }
    step, steps = 0, math.floor(Parameters.seconds * 20)
    Timer:Set(fade, 0.05, 0.05, steps * #sky)
end
