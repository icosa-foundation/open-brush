-- Place the artwork around the sketch origin. Eight clicks make a full turn.
local degrees = 45

function OnTrigger()
    User.rotation = Rotation:New(0, degrees, 0) * User.rotation
end
