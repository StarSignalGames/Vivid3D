module Demo
virtual class Animal
    virtual func speak()
        return "..."
    end
end
class Cat < Animal
    override func speak()
        return "meow"
    end
end
func main()
    mut c = new Cat()
    print(c.speak())
    return 1
end
