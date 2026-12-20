Settings = {
    description="Leave a painted trail beneath you as you move."
}

-- Walk, fly or grab the world to leave a thread beneath your path.
-- Large jumps start a new thread instead of drawing across a teleport.
Parameters = {
    seconds = { label = "Duration", type = "float", min = 1, max = 60, default = 15 },
    below = { label = "Below head", type = "float", min = 0.1, max = 5, default = 1.2 },
    jump = { label = "Break distance", type = "float", min = 0.2, max = 10, default = 2 },
    ink = { label = "Ink", type = "color", default = Color:New(0.19, 0.85, 0.72) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.06 }
}

function OnTrigger()
    local points = {}
    local finish = App.time + Parameters.seconds
    local function flush()
        if #points > 1 then
            Path:New(points):DrawPreview("Ink", Parameters.width, Parameters.ink)
            points = {points[#points]}
        end
    end
    local function sample()
        local p = Headset.position - Vector3.up * Parameters.below
        local distance = #points > 0 and (p - points[#points]).magnitude or 0
        if distance > Parameters.jump then
            flush()
            points = {}
        end
        if #points == 0 or distance > Parameters.width * 0.25 then table.insert(points, p) end
        if #points >= 5 or App.time >= finish then flush() end
        if App.time >= finish then Timer:Unset(sample) end
    end
    Timer:Set(sample, 0.05)
end
