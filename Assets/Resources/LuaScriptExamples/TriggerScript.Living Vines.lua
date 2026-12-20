Settings = {
    description="Grow a new branching vine in front of the viewer."
}

-- Grow a branching tendril in front of the visitor. Each visit plants a new seed.
Parameters = {
    distance = { label = "Distance", type = "float", min = 1, max = 20, default = 5 },
    length = { label = "Stem length", type = "float", min = 0.5, max = 10, default = 3 },
    forks = { label = "Generations", type = "int", min = 1, max = 5, default = 4 },
    ink = { label = "Ink", type = "color", default = Color:New(0.19, 0.85, 0.72) },
    width = { label = "Line width", type = "float", min = 0.01, max = 0.5, default = 0.06 }
}

function OnTrigger()
    local origin = Headset.position + Headset.direction * Parameters.distance
    local right = Rotation:RotateVector(Headset.rotation, Vector3.right)
    local up = Rotation:RotateVector(Headset.rotation, Vector3.up)
    local normal = Headset.direction
    local function sprout(base, angle, length, depth, side)
        local points, tip = {base}, base
        local curl = side * (0.6 + Random.value * 1.5)
        for i = 1, 12 do
            local t = i / 12
            local a = angle + curl * t * t
            local heading = up * math.cos(a) + right * math.sin(a)
            tip = tip + (heading + normal * (0.2 * math.sin(t * 5 + angle))) * (length / 12)
            table.insert(points, tip)
        end
        Path:New(points):DrawPreview("Ink", Parameters.width * (0.45 + depth * 0.2), Parameters.ink)
        if depth == 1 then return end
        Timer:After(0.16, function()
            sprout(points[8], angle - side * 0.7, length * 0.56, depth - 1, -side)
            sprout(tip, angle + curl, length * 0.72, depth - 1, side)
        end)
    end
    sprout(origin - up * (Parameters.length * 0.45), Random.value - 0.5,
           Parameters.length, Parameters.forks, Random.value < 0.5 and -1 or 1)
end
