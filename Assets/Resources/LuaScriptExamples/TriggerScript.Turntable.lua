Settings = {
    description="Rotate selected layers or the whole sketch in steps."
}

-- Spin selected parts as one sculpture. Leave Layers empty to turn the whole sketch.
-- Two triggers with opposite angles make a pair of left and right controls.
Parameters = {
    layers = { label = "Layers", type = "layer", allowMultiple = true },
    degrees = { label = "Degrees per turn", type = "int", min = -180, max = 180, default = 45 },
    seconds = { label = "Seconds", type = "float", min = 0.1, max = 3, default = 0.6 }
}

function OnTrigger()
    local layers = Parameters.layers
    local turn = Rotation:New(0, Parameters.degrees, 0)
    if layers.count == 0 then
        User.rotation = turn * User.rotation
        return
    end

    local centre = Vector3.zero
    for i = 0, layers.count - 1 do
        if layers[i].moving then return end
        centre = centre + layers[i].center
    end
    centre = centre / layers.count
    for i = 0, layers.count - 1 do
        layers[i]:RotateAround(centre, turn, Parameters.seconds)
    end
end
