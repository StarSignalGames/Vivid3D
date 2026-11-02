module Maths
# Unit quaternion (x,y,z,w). Bridged to OpenTK.Mathematics.Quaternion at the host boundary.
class Quaternion
    float mut x = 0.0
    float mut y = 0.0
    float mut z = 0.0
    float mut w = 1.0

    func operator *(other)
        mut r = new Quaternion()
        r.x = w*other.x + x*other.w + y*other.z - z*other.y
        r.y = w*other.y - x*other.z + y*other.w + z*other.x
        r.z = w*other.z + x*other.y - y*other.x + z*other.w
        r.w = w*other.w - x*other.x - y*other.y - z*other.z
        return r
    end

    func Identity()
        return new Quaternion()
    end

    func Invert(q)
        mut lenSq = q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w
        mut r = new Quaternion()
        if lenSq < 0.00000001
            return r
        end
        mut inv = 1.0 / lenSq
        r.x = 0.0 - q.x * inv
        r.y = 0.0 - q.y * inv
        r.z = 0.0 - q.z * inv
        r.w = q.w * inv
        return r
    end

    func Slerp(a, b, t)
        mut ax = a.x
        mut ay = a.y
        mut az = a.z
        mut aw = a.w
        mut bx = b.x
        mut by = b.y
        mut bz = b.z
        mut bw = b.w
        mut cos = ax*bx + ay*by + az*bz + aw*bw
        if cos < 0.0
            bx = 0.0 - bx
            by = 0.0 - by
            bz = 0.0 - bz
            bw = 0.0 - bw
        end
        mut r = new Quaternion()
        r.x = ax + (bx - ax) * t
        r.y = ay + (by - ay) * t
        r.z = az + (bz - az) * t
        r.w = aw + (bw - aw) * t
        mut lenSq = r.x*r.x + r.y*r.y + r.z*r.z + r.w*r.w
        if lenSq < 0.00000001
            return a
        end
        mut inv = 1.0 / MathF.Sqrt(lenSq)
        r.x = r.x * inv
        r.y = r.y * inv
        r.z = r.z * inv
        r.w = r.w * inv
        return r
    end
end
