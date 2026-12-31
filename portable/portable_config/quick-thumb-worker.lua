-- Runs only in the background preview decoder. The mailbox carries a sequence number and seek position.
local mp = require 'mp'
local options = {base=''}
require('mp.options').read_options(options,'quick-thumb-worker')
if options.base=='' then return end

local last, ready, pending = 0, false, nil
local base = options.base

mp.register_event('playback-restart',function()
    ready = true
    if pending then pending.restarted = true end
end)

local function publish(serial, ok)
    local result = io.open(base..'.result.tmp','wb')
    if not result then return end
    result:write(string.format('%d %s\n',serial,ok and 'ok' or 'miss'))
    result:close()
    os.remove(base..'.result')
    os.rename(base..'.result.tmp',base..'.result')
end

mp.add_periodic_timer(.02,function()
    if not ready then return end
    if pending then
        local frame = pending.restarted and io.open(base..'.raw','rb')
        if frame then
            frame:close()
            publish(pending.serial,true)
            pending = nil
        elseif mp.get_time()-pending.sent > 4 then
            publish(pending.serial,false)
            pending = nil
        end
        return
    end
    local file=io.open(base..'.request','rb')
    if not file then return end
    local request=file:read(80) or ''
    file:close()
    local sequence,seconds=request:match('^(%d+) (%d+%.%d+)\n$')
    sequence,seconds=tonumber(sequence),tonumber(seconds)
    if not sequence or not seconds or sequence<=last then return end
    last=sequence
    os.remove(base..'.request')
    os.remove(base..'.raw')
    pending = {serial=sequence,sent=mp.get_time()}
    mp.commandv('seek',seconds,'absolute+exact')
end)
