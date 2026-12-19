-- Turn around the sketch origin. Use a negative angle to reverse direction.
Parameters = {
    degrees = { label = "Degrees per turn", type = "int", min = -180, max = 180, default = 45 }
}

function OnTrigger()
    User.rotation = Rotation:New(0, Parameters.degrees, 0) * User.rotation
end
