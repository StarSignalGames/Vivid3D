module Editor
# Base class for project Editor/*.editormod windows. Menu path is set in Init()
# via set_menu("Top/Sub"). UI is built in Build() with a declarative ui … end block.

virtual class EditorWindow
    virtual func Init()
    end

    virtual func Build()
    end
end
