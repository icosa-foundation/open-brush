-- Set a different hint, credit or description on each trigger.
Parameters = {
    message = { label = "Caption", type = "text", default = "Welcome to my sketch!" }
}

function OnTrigger()
    print(Parameters.message)
end
